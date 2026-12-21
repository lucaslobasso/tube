// Shared building blocks of the screens.

import { useEffect, useRef, useState } from 'preact/hooks'
import type { ComponentChildren } from 'preact'
import type { Card, Track } from '../api'
import { IME_CANCEL, IME_DONE, isTizen } from '../platform'
import { artistNames } from '../player'
import { useAccount } from '../account'
import { isInPlaylist, isLiked, useMarks } from '../marks'
import { focusInside, useApp } from './app'
import { focusEl, keysMode, move } from './focus'
import { openTrackMenu } from './overlays'
import { Icon } from './transit/src/Icon'
import type { IconName } from './transit/src/Icon'

export { Icon }
export type { IconName }

// ---- data -----------------------------------------------------------------------------

export interface AsyncState<T> {
  data: T | undefined
  error: Error | undefined
  loading: boolean
  /** Refetches; the promise settles when the new data (or error) is in. */
  reload(): Promise<void>
}

/** Runs `fn` whenever `deps` change; results of superseded runs are dropped. */
export function useAsync<T>(fn: () => Promise<T>, deps: unknown[]): AsyncState<T> {
  const [state, setState] = useState<{ data?: T; error?: Error; loading: boolean }>({ loading: true })
  const fnRef = useRef(fn)
  fnRef.current = fn
  const gen = useRef(0)
  const run = (): Promise<void> => {
    const g = ++gen.current
    setState((s) => ({ data: s.data, loading: true }))
    return fnRef.current().then(
      (data) => { if (g === gen.current) setState({ data, loading: false }) },
      (e) => { if (g === gen.current) setState((s) => ({ data: s.data, error: e instanceof Error ? e : new Error(String(e)), loading: false })) },
    )
  }
  useEffect(() => { void run() }, deps)
  useEffect(() => () => { gen.current++ }, [])
  return { data: state.data, error: state.error, loading: state.loading, reload: run }
}

/**
 * Shows a spinner, an error with Retry, or the content. When the content arrives and nothing has
 * focus yet (the screen opened before its data), the screen's first item gets it, so the remote
 * works right away.
 */
export function Loader<T>(props: { state: AsyncState<T>; children: (data: T) => ComponentChildren; skeleton?: ComponentChildren }) {
  const { data, error } = props.state
  const mark = useRef<HTMLSpanElement>(null)
  const ready = data !== undefined || !!error
  useEffect(() => {
    if (!ready || !mark.current) return
    const screen = mark.current.closest('.screen') as HTMLElement | null
    const a = document.activeElement
    if (!screen || screen.classList.contains('screen-hidden') || !keysMode()) return
    if (a && a !== document.body && screen.contains(a)) return
    if (a && a !== document.body && a.closest('.bar, .nav')) return
    focusInside(screen)
  }, [ready])
  return (
    <>
      <span ref={mark} class="loader-mark" />
      {data !== undefined
        ? props.children(data)
        : error
          ? <ErrorState text={error.message} onRetry={props.state.reload} />
          : props.skeleton || <Spinner />}
    </>
  )
}

// ---- formatting -----------------------------------------------------------------------

export function clock(seconds: number): string {
  const total = Math.max(0, Math.floor(seconds))
  const h = Math.floor(total / 3600)
  const m = Math.floor((total % 3600) / 60)
  const s = total % 60
  const pad = (n: number) => (n < 10 ? '0' : '') + n
  return h ? h + ':' + pad(m) + ':' + pad(s) : m + ':' + pad(s)
}

// ---- small pieces ---------------------------------------------------------------------

export function Button(props: {
  onClick: () => void
  children: ComponentChildren
  primary?: boolean
  first?: boolean
  fk?: string
  class?: string
  title?: string
}) {
  return (
    <button
      type="button"
      class={'btn' + (props.primary ? ' btn-primary' : '') + (props.class ? ' ' + props.class : '')}
      data-f=""
      data-fk={props.fk}
      data-f-first={props.first ? '' : undefined}
      tabIndex={-1}
      title={props.title}
      onClick={props.onClick}
    >
      {props.children}
    </button>
  )
}

export function Spinner() {
  return <div class="spinner-wrap"><div class="spinner" role="status" aria-label="Loading" /></div>
}

/** Something failed: danger icon and wording (the accent is red too, so colour alone is not enough). */
export function ErrorState(props: { text: string; title?: string; onRetry?: () => void }) {
  return (
    <div class="error" role="alert">
      <Icon name="error" class="state-icon" />
      <h2 class="state-title">{props.title || 'Something went wrong'}</h2>
      <p class="state-text">{props.text}</p>
      {props.onRetry
        ? <div class="state-actions"><Button onClick={props.onRetry} first><Icon name="refresh" />Try again</Button></div>
        : null}
    </div>
  )
}

/** Nothing to show yet, or nothing found. */
export function EmptyState(props: { icon: IconName; title: string; text?: ComponentChildren; children?: ComponentChildren; class?: string }) {
  return (
    <div class={'empty' + (props.class ? ' ' + props.class : '')}>
      <Icon name={props.icon} class="state-icon" />
      <h2 class="state-title">{props.title}</h2>
      {props.text ? <p class="state-text">{props.text}</p> : null}
      {props.children ? <div class="state-actions">{props.children}</div> : null}
    </div>
  )
}

/** Inline error text: a danger icon plus the message. */
export function ErrorText(props: { text: string }) {
  return <span class="error-text"><Icon name="error" />{props.text}</span>
}

/** Placeholder tiles while a shelf page loads. */
export function ShelfSkeleton(props: { rows?: number }) {
  const rows: number[] = []
  for (let i = 0; i < (props.rows || 2); i++) rows.push(i)
  return (
    <div aria-hidden="true">
      {rows.map((r) => (
        <section class="shelf" key={r}>
          <div class="skeleton skeleton-title" />
          <div class="shelf-scroll">
            <div class="shelf-track">
              {[0, 1, 2, 3, 4, 5, 6, 7].map((i) => (
                <div class="tile" key={i}>
                  <div class="skeleton tile-skel" />
                  <div class="skeleton skeleton-line" />
                  <div class="skeleton skeleton-line skeleton-line-short" />
                </div>
              ))}
            </div>
          </div>
        </section>
      ))}
    </div>
  )
}

const RETRY_MS = [800, 2500]

/**
 * An image, requested at the size shown, through the server's image cache. A failed image is
 * retried twice before showing a placeholder.
 */
export function Art(props: { src: string; px: number; class?: string; round?: boolean }) {
  const { api } = useApp()
  const url = api.img(props.src, props.px)
  const [state, setState] = useState({ url, attempt: 0, failed: false })
  const timer = useRef(0)
  const current = state.url === url ? state : { url, attempt: 0, failed: false }
  useEffect(() => () => clearTimeout(timer.current), [])

  const onError = () => {
    if (current.attempt >= RETRY_MS.length) {
      setState({ url, attempt: current.attempt, failed: true })
      return
    }
    clearTimeout(timer.current)
    timer.current = window.setTimeout(() => setState({ url, attempt: current.attempt + 1, failed: false }), RETRY_MS[current.attempt])
  }

  return (
    <div class={'art ' + (props.round ? 'art-round ' : '') + (props.class || '')}>
      {url && !current.failed
        // A new key per attempt remounts the <img>, which makes the browser request it again.
        ? <img key={current.attempt} src={url} alt="" onError={onError} {...LAZY} />
        : <Icon name="music" class="art-fallback" />}
    </div>
  )
}

// Off-screen tiles load when scrolled near, which also spreads out the burst. Chromium 63 on
// Tizen 5.0 has no lazy loading, so the TV build leaves the attribute out.
const LAZY: { loading?: 'lazy' } = isTizen ? {} : { loading: 'lazy' }

/**
 * TV-friendly text input. Arrowing onto the field only highlights it; Enter (or a click)
 * starts editing. Focusing the input right away would pop up the TV's on-screen keyboard.
 */
export function TextField(props: {
  value: string
  onInput: (v: string) => void
  onSubmit?: () => void
  placeholder?: string
  first?: boolean
  autoFocus?: boolean
  /** Leading icon; default search. */
  icon?: IconName
  /** URLs, addresses: no ligatures. */
  noLiga?: boolean
  /** Accessible name of the input. */
  label?: string
  class?: string
}) {
  const wrap = useRef<HTMLDivElement>(null)
  const input = useRef<HTMLInputElement>(null)

  useEffect(() => {
    if (props.autoFocus && !isTizen && input.current) input.current.focus()
  }, [])

  const leave = () => {
    if (input.current) input.current.blur()
    focusEl(wrap.current)
  }

  const onKeyDown = (e: KeyboardEvent) => {
    const k = e.keyCode
    if (k === 13 || k === IME_DONE) {
      e.stopPropagation()
      e.preventDefault()
      if (isTizen) leave()
      if (props.onSubmit) props.onSubmit()
    } else if (k === 27 || k === IME_CANCEL || k === 10009) {
      e.stopPropagation()
      e.preventDefault()
      leave()
    } else if (k === 40 || (k === 38 && isTizen)) {
      e.stopPropagation()
      e.preventDefault()
      leave()
      move(k === 38 ? 'up' : 'down')
    }
  }

  return (
    <div
      ref={wrap}
      class={'field' + (props.noLiga ? ' no-liga' : '') + (props.class ? ' ' + props.class : '')}
      data-f=""
      data-f-first={props.first ? '' : undefined}
      tabIndex={-1}
      onClick={() => { if (input.current && document.activeElement !== input.current) input.current.focus() }}
    >
      <Icon name={props.icon || 'search'} />
      <input
        ref={input}
        type="text"
        tabIndex={-1}
        value={props.value}
        placeholder={props.placeholder}
        autoComplete="off"
        spellcheck={false}
        aria-label={props.label || props.placeholder}
        onInput={(e) => props.onInput((e.currentTarget as HTMLInputElement).value)}
        onKeyDown={onKeyDown}
      />
    </div>
  )
}

// ---- cards and rows ---------------------------------------------------------------------

/** Opens a card: songs and videos play (with their radio), the rest open their page. */
export function useOpenCard(): (c: Card) => void {
  const { nav, player } = useApp()
  return (c) => {
    if ((c.kind === 'song' || c.kind === 'video') && c.track) player.playSong(c.track)
    else if (c.kind === 'album') nav.push({ name: 'album', id: c.id })
    else if (c.kind === 'playlist') nav.push({ name: 'playlist', id: c.id })
    else if (c.kind === 'artist') nav.push({ name: 'artist', id: c.id })
  }
}

export function Tile(props: { card: Card; first?: boolean }) {
  const open = useOpenCard()
  const c = props.card
  const wide = c.kind === 'video'
  return (
    <div
      class={'card tile' + (wide ? ' tile-wide' : '') + (c.kind === 'artist' ? ' tile-round' : '')}
      data-f=""
      data-f-first={props.first ? '' : undefined}
      tabIndex={-1}
      title={c.title}
      onClick={() => open(c)}
    >
      <div class={'card-box ' + (wide ? 'card-box-thumb' : 'card-box-square')}>
        <Art src={c.thumb} px={wide ? 400 : 300} round={c.kind === 'artist'} class="card-img" />
      </div>
      <div class="card-meta">
        <div class="card-title">{c.title}</div>
        <div class="card-sub">{c.subtitle}</div>
      </div>
    </div>
  )
}

/** A shelf of tiles: a horizontal carousel, or with `grid` all tiles wrapped into rows (page scrolls vertically). */
export function ShelfRow(props: { title: string; items: Card[]; first?: boolean; grid?: boolean }) {
  const tiles = props.items.map((c, i) => <Tile key={c.kind + c.id + i} card={c} first={props.first && i === 0} />)
  return (
    <section class="shelf">
      <h2 class="section-title">{props.title}</h2>
      {props.grid
        ? <div class="shelf-grid">{tiles}</div>
        : (
          <div class="shelf-scroll" data-hscroll="">
            <div class="shelf-track">{tiles}</div>
          </div>
        )}
    </section>
  )
}

const STEP = 60

/**
 * A track list. Long lists render in steps of 60 rows: the next step appears when focus or
 * scrolling gets near the end, so a 500-track playlist does not stall a TV.
 */
export function TrackList(props: {
  tracks: Track[]
  onPlay: (index: number) => void
  showArt?: boolean
  showAlbum?: boolean
  currentId?: string
  firstFocus?: boolean
}) {
  const { api } = useApp()
  const [limit, setLimit] = useState(STEP)
  const root = useRef<HTMLDivElement>(null)
  // Signed in: each row gets a menu button (like, dislike, add to playlist). Right from a row reaches it.
  const menu = useAccount().state === 'signedIn'

  const total = props.tracks.length
  const shown = props.tracks.slice(0, limit)
  // Signed in: a heart on liked songs and a playlist mark on songs already in one of your playlists.
  useMarks(api, shown.map((t) => t.id), menu)
  const more = () => setLimit((l) => Math.min(total, l + STEP))

  useEffect(() => {
    const el = root.current
    const page = el ? (el.closest('[data-vscroll]') as HTMLElement | null) : null
    if (!page || limit >= total) return
    const onScroll = () => {
      if (page.scrollTop + page.clientHeight > page.scrollHeight - 600) more()
    }
    page.addEventListener('scroll', onScroll)
    return () => page.removeEventListener('scroll', onScroll)
  }, [limit, total])

  return (
    <div class="tracks list" ref={root}>
      {shown.map((t, i) => (
        <div
          key={t.id + ':' + i}
          class={'track list-item' + (t.id === props.currentId ? ' is-current' : '')}
          data-f=""
          data-f-first={props.firstFocus && i === 0 ? '' : undefined}
          tabIndex={-1}
          onClick={() => props.onPlay(i)}
          onFocus={() => { if (i >= limit - 8) more() }}
        >
          {props.showArt
            ? <Art src={t.thumb} px={120} class="list-lead track-art" />
            : <div class="list-lead track-num tnum">{t.id === props.currentId ? <Icon name="volume-2" /> : i + 1}</div>}
          <div class="list-main">
            <div class="list-title">{t.title}</div>
            <div class="list-sub">{artistNames(t)}{props.showAlbum && t.album ? ' · ' + t.album.name : ''}</div>
          </div>
          {menu ? <TrackMarks id={t.id} /> : null}
          <div class="list-side tnum">{t.duration ? clock(t.duration) : ''}</div>
          {menu ? (
            <button
              type="button"
              class="btn btn-icon btn-ghost btn-sm track-more"
              data-f=""
              tabIndex={-1}
              title="More"
              aria-label={'More for ' + t.title}
              onClick={(e) => { e.stopPropagation(); openTrackMenu(t) }}
            >
              <Icon name="more-vertical" />
            </button>
          ) : null}
        </div>
      ))}
    </div>
  )
}

/** The small marks of a song row: liked (heart), in one of your playlists (list). Not focusable. */
function TrackMarks(props: { id: string }) {
  const liked = isLiked(props.id)
  const listed = isInPlaylist(props.id)
  if (!liked && !listed) return null
  const label = liked && listed ? 'Liked, in a playlist' : liked ? 'Liked' : 'In a playlist'
  return (
    <span class="track-marks" title={label} aria-label={label} role="img">
      {liked ? <Icon name="heart-filled" class="mark-liked" /> : null}
      {listed ? <Icon name="list-view" class="mark-listed" /> : null}
    </span>
  )
}

// ---- tabs -------------------------------------------------------------------------------

export function Tabs(props: { children: ComponentChildren }) {
  return <div class="tabs" role="tablist">{props.children}</div>
}

export function TabButton(props: { label: string; on: boolean; onClick(): void; first?: boolean }) {
  return (
    <button
      type="button"
      class={'chip tab' + (props.on ? ' is-current' : '')}
      data-f=""
      data-f-first={props.first ? '' : undefined}
      tabIndex={-1}
      role="tab"
      aria-selected={props.on}
      onClick={props.onClick}
    >
      {props.label}
    </button>
  )
}
