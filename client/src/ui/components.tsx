// Shared building blocks of the screens.

import { useEffect, useRef, useState } from 'preact/hooks'
import type { ComponentChildren } from 'preact'
import type { Card, Track } from '../api'
import { IME_CANCEL, IME_DONE, isTizen } from '../platform'
import { artistNames } from '../player'
import { focusInside, useApp } from './app'
import { focusEl, move } from './focus'

// ---- data -----------------------------------------------------------------------------

export interface AsyncState<T> {
  data: T | undefined
  error: Error | undefined
  loading: boolean
  reload(): void
}

/** Runs `fn` whenever `deps` change; results of superseded runs are dropped. */
export function useAsync<T>(fn: () => Promise<T>, deps: unknown[]): AsyncState<T> {
  const [state, setState] = useState<{ data?: T; error?: Error; loading: boolean }>({ loading: true })
  const fnRef = useRef(fn)
  fnRef.current = fn
  const gen = useRef(0)
  const run = () => {
    const g = ++gen.current
    setState((s) => ({ data: s.data, loading: true }))
    fnRef.current().then(
      (data) => { if (g === gen.current) setState({ data, loading: false }) },
      (e) => { if (g === gen.current) setState((s) => ({ data: s.data, error: e instanceof Error ? e : new Error(String(e)), loading: false })) },
    )
  }
  useEffect(run, deps)
  useEffect(() => () => { gen.current++ }, [])
  return { data: state.data, error: state.error, loading: state.loading, reload: run }
}

/**
 * Shows a spinner, an error with Retry, or the content. When the content arrives and nothing has
 * focus yet (the screen opened before its data), the screen's first item gets it, so the remote
 * works right away.
 */
export function Loader<T>(props: { state: AsyncState<T>; children: (data: T) => ComponentChildren }) {
  const { data, error } = props.state
  const mark = useRef<HTMLSpanElement>(null)
  const ready = data !== undefined || !!error
  useEffect(() => {
    if (!ready || !mark.current) return
    const screen = mark.current.closest('.screen') as HTMLElement | null
    const a = document.activeElement
    if (!screen || screen.classList.contains('screen-hidden')) return
    if (a && a !== document.body && screen.contains(a)) return
    if (a && a !== document.body && a.closest('.bar, .rail')) return
    focusInside(screen)
  }, [ready])
  return (
    <>
      <span ref={mark} class="loader-mark" />
      {data !== undefined ? props.children(data) : error ? <Message text={error.message} onRetry={props.state.reload} /> : <Spinner />}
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

// ---- icons ----------------------------------------------------------------------------

const PATHS: { [name: string]: string } = {
  play: 'M8 5v14l11-7z',
  pause: 'M6 5h4v14H6zM14 5h4v14h-4z',
  next: 'M6 6l8.5 6L6 18zM16 6h2v12h-2z',
  prev: 'M18 6l-8.5 6L18 18zM6 6h2v12H6z',
  shuffle: 'M10.6 9.2L5.4 4 4 5.4l5.2 5.2 1.4-1.4zM14.5 4l2 2L4 18.6 5.4 20 18 7.5l2 2V4h-5.5zm.3 9.4l-1.4 1.4 3.1 3.1L14.5 20H20v-5.5l-2 2-3.2-3.1z',
  repeat: 'M7 7h10v3l4-4-4-4v3H5v6h2V7zm10 10H7v-3l-4 4 4 4v-3h12v-6h-2v4z',
  home: 'M10 20v-6h4v6h5v-8h3L12 3 2 12h3v8z',
  search: 'M15.5 14h-.8l-.3-.3A6.5 6.5 0 1 0 14 15.5l.3.3v.8l5 5 1.5-1.5-5-5zm-6 0a4.5 4.5 0 1 1 0-9 4.5 4.5 0 0 1 0 9z',
  queue: 'M3 6h12v2H3zm0 4h12v2H3zm0 4h8v2H3zm14-4v6.2A3 3 0 1 0 19 19V12h3v-2h-5z',
  settings: 'M19.4 13a7.5 7.5 0 0 0 0-2l2.1-1.6-2-3.5-2.5 1a7.3 7.3 0 0 0-1.7-1L15 3h-4l-.4 2.7a7.3 7.3 0 0 0-1.7 1l-2.5-1-2 3.5L6.6 11a7.5 7.5 0 0 0 0 2l-2.1 1.6 2 3.5 2.5-1c.5.4 1.1.7 1.7 1L11 21h4l.4-2.7c.6-.3 1.2-.6 1.7-1l2.5 1 2-3.5-2.2-1.8zM13 15.5a3.5 3.5 0 1 1 0-7 3.5 3.5 0 0 1 0 7z',
  radio: 'M12 10a2 2 0 1 0 0 4 2 2 0 0 0 0-4zm-5.7-2.3l-1.4-1.4a8 8 0 0 0 0 11.4l1.4-1.4a6 6 0 0 1 0-8.6zm11.4-1.4l-1.4 1.4a6 6 0 0 1 0 8.6l1.4 1.4a8 8 0 0 0 0-11.4z',
  add: 'M3 10h11v2H3zm0-4h11v2H3zm0 8h7v2H3zm13-1v-3h-2v3h-3v2h3v3h2v-3h3v-2z',
}

export function Icon(props: { name: string; class?: string }) {
  return (
    <svg class={'icon ' + (props.class || '')} viewBox="0 0 24 24" aria-hidden="true">
      <path d={PATHS[props.name]} fill="currentColor" />
    </svg>
  )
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
  return <div class="spinner-wrap"><div class="spinner" /></div>
}

export function Message(props: { text: string; onRetry?: () => void }) {
  return (
    <div class="message">
      <p>{props.text}</p>
      {props.onRetry ? <Button onClick={props.onRetry} first>Retry</Button> : null}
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
        : <Icon name="queue" class="art-fallback" />}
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
      class="field"
      data-f=""
      data-f-first={props.first ? '' : undefined}
      tabIndex={-1}
      onClick={() => { if (input.current && document.activeElement !== input.current) input.current.focus() }}
    >
      <Icon name="search" class="field-icon" />
      <input
        ref={input}
        type="text"
        tabIndex={-1}
        value={props.value}
        placeholder={props.placeholder}
        autoComplete="off"
        spellcheck={false}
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
  return (
    <div
      class={'tile' + (c.kind === 'video' ? ' tile-wide' : '')}
      data-f=""
      data-f-first={props.first ? '' : undefined}
      tabIndex={-1}
      onClick={() => open(c)}
    >
      <Art src={c.thumb} px={c.kind === 'video' ? 400 : 300} round={c.kind === 'artist'} class="tile-art" />
      <div class="tile-title">{c.title}</div>
      <div class="tile-sub">{c.subtitle}</div>
    </div>
  )
}

export function ShelfRow(props: { title: string; items: Card[]; first?: boolean }) {
  return (
    <section class="shelf">
      <h2 class="shelf-title">{props.title}</h2>
      <div class="shelf-scroll" data-hscroll="">
        <div class="shelf-track">
          {props.items.map((c, i) => <Tile key={c.kind + c.id + i} card={c} first={props.first && i === 0} />)}
        </div>
      </div>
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
  const [limit, setLimit] = useState(STEP)
  const root = useRef<HTMLDivElement>(null)
  const total = props.tracks.length
  const shown = props.tracks.slice(0, limit)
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
    <div class="tracks" ref={root}>
      {shown.map((t, i) => (
        <div
          key={t.id + ':' + i}
          class={'track' + (t.id === props.currentId ? ' track-current' : '')}
          data-f=""
          data-f-first={props.firstFocus && i === 0 ? '' : undefined}
          tabIndex={-1}
          onClick={() => props.onPlay(i)}
          onFocus={() => { if (i >= limit - 8) more() }}
        >
          {props.showArt ? <Art src={t.thumb} px={120} class="track-art" /> : <div class="track-num">{i + 1}</div>}
          <div class="track-main">
            <div class="track-title">{t.title}</div>
            <div class="track-sub">{artistNames(t)}{props.showAlbum && t.album ? ' • ' + t.album.name : ''}</div>
          </div>
          <div class="track-time">{t.duration ? clock(t.duration) : ''}</div>
        </div>
      ))}
    </div>
  )
}
