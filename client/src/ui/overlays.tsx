// Toasts and the one action sheet (track menu, playlist picker). Both are hosted once in Main, so
// any screen can open them. The sheet is its own focus scope: arrows stay inside it, Back closes
// it, and focus goes back to what opened it.

import { useEffect, useRef, useState } from 'preact/hooks'
import type { ComponentChildren, VNode } from 'preact'
import type { PlaylistOption, Track } from '../api'
import { rate, useAccount, useRating } from '../account'
import { artistNames } from '../player'
import { markInPlaylist } from '../marks'
import { focusInside, useApp, useKeys } from './app'
import { Art, Button, ErrorText, Icon, Loader, Spinner, TextField, useAsync } from './components'
import type { IconName } from './components'
import { focusEl, keysMode, popScope, pushScope } from './focus'

// ---- toast ------------------------------------------------------------------------------------

interface ToastMsg { text: string; error: boolean; key: number }
let toastMsg: ToastMsg | null = null
let toastKey = 0
const toastListeners: Array<(t: ToastMsg | null) => void> = []

export function showToast(text: string, error?: boolean): void {
  toastMsg = { text, error: !!error, key: ++toastKey }
  for (const fn of toastListeners.slice()) fn(toastMsg)
}

export function ToastHost() {
  const [t, setT] = useState<ToastMsg | null>(null)
  useEffect(() => {
    const fn = (m: ToastMsg | null) => setT(m)
    toastListeners.push(fn)
    return () => { toastListeners.splice(toastListeners.indexOf(fn), 1) }
  }, [])
  useEffect(() => {
    if (!t) return
    const id = window.setTimeout(() => setT((cur) => (cur && cur.key === t.key ? null : cur)), t.error ? 7000 : 3500)
    return () => clearTimeout(id)
  }, [t])
  if (!t) return null
  return (
    <div class={'toast' + (t.error ? ' toast-error' : ' toast-success')} role="status" key={t.key}>
      <div class="toast-body">{t.text}</div>
    </div>
  )
}

// ---- sheet ------------------------------------------------------------------------------------

interface SheetSpec { title: string; sub?: string; body: () => VNode; key: number }
let sheet: SheetSpec | null = null
let sheetKey = 0
const sheetListeners: Array<(s: SheetSpec | null) => void> = []

function setSheet(s: SheetSpec | null): void {
  sheet = s
  for (const fn of sheetListeners.slice()) fn(s)
}

export function openSheet(title: string, sub: string | undefined, body: () => VNode): void {
  setSheet({ title, sub, body, key: ++sheetKey })
}

export function closeSheet(): void {
  setSheet(null)
}

/** True while the action sheet is open (the update prompt waits for it; it does not wait for playback). */
export function useSheetOpen(): boolean {
  const [open, setOpen] = useState(!!sheet)
  useEffect(() => {
    const fn = (next: SheetSpec | null) => setOpen(!!next)
    sheetListeners.push(fn)
    return () => { sheetListeners.splice(sheetListeners.indexOf(fn), 1) }
  }, [])
  return open
}

export function SheetHost() {
  const [s, setS] = useState<SheetSpec | null>(sheet)
  const ref = useRef<HTMLDivElement>(null)
  const opener = useRef<HTMLElement | null>(null)

  useEffect(() => {
    const fn = (next: SheetSpec | null) => setS(next)
    sheetListeners.push(fn)
    return () => { sheetListeners.splice(sheetListeners.indexOf(fn), 1) }
  }, [])

  const open = !!s
  useEffect(() => {
    const el = ref.current
    if (!open || !el) return
    const a = document.activeElement as HTMLElement | null
    opener.current = a && a !== document.body ? a : null
    pushScope(el)
    return () => {
      popScope(el)
      const back = opener.current
      if (back && document.body.contains(back) && keysMode()) focusEl(back)
    }
  }, [open])

  // New content (another sheet, or the picker after the menu): focus its first row.
  useEffect(() => {
    const el = ref.current
    if (!s || !el || !keysMode()) return
    const id = requestAnimationFrame(() => focusInside(el))
    return () => cancelAnimationFrame(id)
  }, [s ? s.key : 0])

  useKeys((a) => {
    if (a !== 'back') return false
    closeSheet()
    return true
  }, open)

  if (!s) return null
  return (
    <>
      <div class="sheet-backdrop" onClick={closeSheet} />
      <div class="sheet" role="dialog" aria-label={s.title} ref={ref}>
        <div class="sheet-grab" />
        <div class="sheet-head">
          <div class="sheet-title">{s.title}</div>
          {s.sub ? <div class="sheet-sub">{s.sub}</div> : null}
        </div>
        <div class="sheet-body" data-vscroll="" key={s.key}>{s.body()}</div>
      </div>
    </>
  )
}

/** A row of a sheet menu. */
export function MenuRow(props: { icon: IconName; label: string; sub?: string; onClick(): void; first?: boolean; lead?: ComponentChildren; on?: boolean }) {
  return (
    <div
      class={'list-item sheet-row' + (props.on ? ' is-on' : '')}
      data-f=""
      data-f-first={props.first ? '' : undefined}
      tabIndex={-1}
      role="menuitem"
      aria-pressed={props.on === undefined ? undefined : props.on}
      onClick={props.onClick}
    >
      {props.lead || <Icon name={props.icon} />}
      <div class="list-main">
        <div class="list-title">{props.label}</div>
        {props.sub ? <div class="list-sub">{props.sub}</div> : null}
      </div>
    </div>
  )
}

// ---- track actions ------------------------------------------------------------------------------

// The transit icon set has no thumbs: Like is the heart, Dislike the closest "not for me" glyph.
export const LIKE_ICON: IconName = 'heart'
export const LIKED_ICON: IconName = 'heart-filled'
export const DISLIKE_ICON: IconName = 'eye-off'

/** Likes or dislikes a song (optimistic; a refusal is put back and shown). */
export function useRate(): (id: string, pressed: 'like' | 'dislike') => void {
  const { api } = useApp()
  return (id, pressed) => {
    rate(id, pressed, (vid, r) => api.rate(vid, r)).then((err) => { if (err) showToast(err, true) })
  }
}

/** The menu of a track (signed in): like, dislike, add to playlist, artist, album. */
export function openTrackMenu(track: Track): void {
  openSheet(track.title, artistNames(track), () => <TrackMenu track={track} />)
}

export function openPlaylistPicker(track: Track): void {
  openSheet('Add to playlist', track.title, () => <PlaylistPicker track={track} />)
}

function TrackMenu(props: { track: Track }) {
  const { api, nav } = useApp()
  const acct = useAccount()
  const t = props.track
  const signed = acct.state === 'signedIn'
  const rating = useRating(signed ? t.id : undefined, (id) => api.likeStatus(id).then((r) => r.rating))
  const doRate = useRate()
  const artist = t.artists.length && t.artists[0].id ? t.artists[0] : null
  return (
    <div class="list list-menu" role="menu">
      {signed ? (
        <>
          <MenuRow first icon={rating === 'like' ? LIKED_ICON : LIKE_ICON} label={rating === 'like' ? 'Liked' : 'Like'} on={rating === 'like'} onClick={() => doRate(t.id, 'like')} />
          <MenuRow icon={DISLIKE_ICON} label={rating === 'dislike' ? 'Disliked' : 'Dislike'} on={rating === 'dislike'} onClick={() => doRate(t.id, 'dislike')} />
          <MenuRow icon="playlist-add" label="Add to playlist" onClick={() => openPlaylistPicker(t)} />
        </>
      ) : null}
      {artist ? <MenuRow first={!signed} icon="user" label="Go to artist" sub={artist.name} onClick={() => { closeSheet(); nav.push({ name: 'artist', id: artist.id }) }} /> : null}
      {t.album && t.album.id ? <MenuRow first={!signed && !artist} icon="music" label="Go to album" sub={t.album.name} onClick={() => { closeSheet(); nav.push({ name: 'album', id: t.album!.id }) }} /> : null}
    </div>
  )
}

function PlaylistPicker(props: { track: Track }) {
  const { api } = useApp()
  const t = props.track
  const state = useAsync(() => api.myPlaylists(t.id), [t.id])
  const [creating, setCreating] = useState(false)
  const [title, setTitle] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const ref = useRef<HTMLDivElement>(null)

  // The list arrives after the sheet opened (and the form swaps with it): keep the remote working.
  useEffect(() => {
    const el = ref.current
    if (!el || !keysMode() || el.contains(document.activeElement)) return
    focusInside(el)
  }, [state.data, creating])

  const add = (p: PlaylistOption) => {
    if (busy) return
    if (p.contains) {
      showToast('Already in ' + p.title)
      return
    }
    setBusy(true)
    api.addToPlaylist(p.id, t.id).then(() => {
      markInPlaylist(t.id)
      closeSheet()
      showToast('Added to ' + p.title)
    }, (e: Error) => {
      setBusy(false)
      setError(e.message)
    })
  }

  const create = () => {
    const name = title.trim()
    if (!name || busy) return
    setBusy(true)
    api.createPlaylist(name, t.id).then(() => {
      markInPlaylist(t.id)
      closeSheet()
      showToast('Created ' + name)
    }, (e: Error) => {
      setBusy(false)
      setError(e.message)
    })
  }

  return (
    <div class="picker" ref={ref}>
      {error ? <p class="field-hint"><ErrorText text={error} /></p> : null}
      {busy ? <Spinner /> : null}
      {creating ? (
        <div class="picker-new">
          <div class="field-label">New playlist (private)</div>
          <TextField value={title} onInput={setTitle} onSubmit={create} placeholder="Playlist name" icon="playlist-add" label="Playlist name" first autoFocus />
          <div class="actions picker-actions">
            <Button primary onClick={create}><Icon name="plus" />Create</Button>
            <Button onClick={() => setCreating(false)}>Cancel</Button>
          </div>
        </div>
      ) : (
        <Loader state={state}>
          {(r) => (
            <div class="list list-menu" role="menu">
              <MenuRow first icon="plus" label="New playlist" onClick={() => setCreating(true)} />
              {r.playlists.map((p) => (
                <MenuRow
                  key={p.id}
                  icon="playlist-add"
                  label={p.title}
                  sub={p.contains ? 'Already in it' : undefined}
                  lead={<Art src={p.thumb} px={120} class="list-lead picker-art" />}
                  onClick={() => add(p)}
                />
              ))}
            </div>
          )}
        </Loader>
      )}
    </div>
  )
}
