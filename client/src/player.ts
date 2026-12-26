// The one audio element, the queue around it, and the endless radio that keeps music going.

import { thumb } from './api'
import type { Api, RadioSeed, Track } from './api'
import { artPx, isLow } from './low'
import { rlog } from './ui/transit/src/shell/remote-log'
import { isTizen, postToHost } from './platform'
import { noteRecent, trackRecent } from './recent'
import { appendUnique, needsMore, nextIndex, prevIndex, shuffleUpcoming } from './queue'
import type { Repeat } from './queue'
import { loadVol, saveVol } from './store'
import { fromGain, toGain } from './volume'

export interface PlayerState {
  tracks: Track[]
  index: number
  playing: boolean
  /** Waiting for audio (resolving the stream, buffering). */
  loading: boolean
  repeat: Repeat
  error: string
}

type Listener = (s: PlayerState) => void

/* eslint-disable @typescript-eslint/no-explicit-any */
const nav = navigator as any

export class Player {
  readonly audio: HTMLAudioElement
  private s: PlayerState = { tracks: [], index: -1, playing: false, loading: false, repeat: 'off', error: '' }
  private listeners: Listener[] = []
  private radio: RadioSeed | null = null
  private radioCont: string | undefined
  private radioBusy = false
  private radioDone = false
  private failures = 0
  private prepared = ''
  /** Id of the track the audio element holds; '' while the next src is not set yet (the element still has the old track). */
  private audioId = ''
  private vol = loadVol(isTizen)

  constructor(private api: Api) {
    const a = document.createElement('audio')
    a.preload = isLow() ? 'metadata' : 'auto'
    a.volume = toGain(this.vol)
    this.audio = a
    a.addEventListener('playing', () => { this.failures = 0; this.set({ playing: true, loading: false, error: '' }); this.postState(); this.prepareNext() })
    a.addEventListener('pause', () => this.set({ playing: false }))
    a.addEventListener('waiting', () => this.set({ loading: true }))
    a.addEventListener('canplay', () => this.set({ loading: false }))
    a.addEventListener('seeked', () => this.postState()) // seeks and repeat-one: the host restarts its progress bar
    a.addEventListener('ended', () => this.advance(false))
    a.addEventListener('error', () => this.onError())
    a.addEventListener('volumechange', () => {
      // Our own change keeps p; anything else (Media Session, other code) maps back through the curve.
      if (Math.abs(a.volume - toGain(this.vol)) > 1e-4) this.vol = fromGain(a.volume)
      saveVol(this.vol)
    })
    this.setupMediaSession()
  }

  /** The volume slider position (0..1); the audio gain is its cube. */
  get volume(): number { return this.vol }
  setVolume(p: number): void {
    this.vol = Math.max(0, Math.min(1, Math.round(p * 100) / 100))
    this.audio.volume = toGain(this.vol)
    saveVol(this.vol)
  }

  get state(): PlayerState { return this.s }
  get current(): Track | null { return this.s.index >= 0 ? this.s.tracks[this.s.index] || null : null }

  subscribe(fn: Listener): () => void {
    this.listeners.push(fn)
    return () => {
      const i = this.listeners.indexOf(fn)
      if (i >= 0) this.listeners.splice(i, 1)
    }
  }

  private set(patch: Partial<PlayerState>): void {
    const prev = this.s
    const next = { ...prev, ...patch }
    if (prev.tracks === next.tracks && prev.index === next.index && prev.playing === next.playing &&
      prev.loading === next.loading && prev.repeat === next.repeat && prev.error === next.error) return
    this.s = next
    for (let i = 0; i < this.listeners.length; i++) this.listeners[i](next)
    if (prev.index !== next.index || prev.tracks !== next.tracks) this.updateMediaSession()
    if (prev.playing !== next.playing && nav.mediaSession) {
      try { nav.mediaSession.playbackState = next.playing ? 'playing' : 'paused' } catch (e) { /* old engines */ }
    }
    this.postState()
  }

  /** The Windows host's tray and Discord presence. Position and duration are only the element's once it holds this track. */
  private postState(): void {
    const t = this.current
    const live = !!t && this.audioId === t.id
    postToHost({
      type: 'state', playing: this.s.playing, loading: this.s.loading,
      title: t ? t.title : '', artist: t ? artistNames(t) : '', album: t && t.album ? t.album.name : '',
      thumb: t ? thumb(t.thumb, 512) : '', // Google's own URL for Discord, never api.img() (local, may carry a media token)
      position: live ? this.audio.currentTime || 0 : 0, duration: live ? this.duration() : t ? t.duration : 0,
    })
  }

  // ---- playing ------------------------------------------------------------------------

  /**
   * Plays `tracks` from `start`. With `radio`, more tracks are fetched as the queue runs low.
   * Without one, the radio starts from the last track once the list ends, so music keeps going.
   */
  play(tracks: Track[], start: number, radio?: RadioSeed): void {
    if (!tracks.length) return
    this.radio = radio || null
    this.radioCont = undefined
    this.radioDone = false
    this.failures = 0
    this.set({ tracks: tracks.slice(), index: Math.max(0, Math.min(start, tracks.length - 1)), error: '' })
    this.load()
    this.topUp()
  }

  /** Plays one song now and builds its radio. */
  playSong(track: Track): void {
    noteRecent(this.api, trackRecent(track))
    this.play([track], 0, { id: track.id })
  }

  /** Starts a radio from a seed alone (an artist mix): the first page decides the first track. */
  startRadio(seed: RadioSeed): void {
    this.radio = seed
    this.radioCont = undefined
    this.radioDone = false
    this.set({ loading: true, error: '' })
    this.api.radio(seed).then((r) => {
      if (!r.tracks.length) throw new Error('This radio is empty')
      this.radioCont = r.continuation
      this.radioDone = !r.continuation
      this.set({ tracks: r.tracks, index: 0 })
      this.load()
    }).catch((e: Error) => this.set({ loading: false, error: e.message }))
  }

  jump(index: number): void {
    if (index < 0 || index >= this.s.tracks.length) return
    this.set({ index })
    this.load()
    this.topUp()
  }

  /** Adds a track right after the current one. */
  playNext(track: Track): void {
    if (this.s.index < 0) return this.playSong(track)
    const tracks = this.s.tracks.slice()
    tracks.splice(this.s.index + 1, 0, track)
    this.set({ tracks })
    this.prepareNext()
  }

  toggle(): void {
    if (!this.current) return
    if (this.audio.paused) this.resume()
    else this.audio.pause()
  }

  resume(): void {
    if (!this.current) return
    const p = this.audio.play() as Promise<void> | undefined
    if (p && p.catch) p.catch(() => undefined)
  }

  pause(): void { this.audio.pause() }

  next(): void { this.advance(true) }

  prev(): void {
    const i = prevIndex(this.s, this.audio.currentTime || 0)
    if (i === this.s.index) {
      this.seek(0)
      return
    }
    this.jump(i)
  }

  seek(seconds: number): void {
    if (!this.current) return
    const d = this.duration()
    let t = Math.max(0, seconds)
    if (d > 0) t = Math.min(t, d - 0.5)
    try { this.audio.currentTime = t } catch (e) { /* not seekable yet */ }
  }

  skipBy(seconds: number): void { this.seek((this.audio.currentTime || 0) + seconds) }

  position(): number { return this.audio.currentTime || 0 }

  /** Known duration: the element's when loaded, otherwise the track's metadata. */
  duration(): number {
    const d = this.audio.duration
    if (d && isFinite(d)) return d
    const t = this.current
    return t ? t.duration : 0
  }

  cycleRepeat(): void {
    const order: Repeat[] = ['off', 'all', 'one']
    this.set({ repeat: order[(order.indexOf(this.s.repeat) + 1) % order.length] })
  }

  shuffle(): void {
    if (this.s.index < 0) return
    this.set({ tracks: shuffleUpcoming(this.s) })
    this.prepareNext()
  }

  private advance(manual: boolean): void {
    const i = nextIndex(this.s, manual)
    if (i < 0) {
      // End of the list. Keep going with a radio from the last track, if we have not already.
      const last = this.current
      if (last && !this.radio) {
        this.radio = { id: last.id }
        this.topUp(() => { if (this.s.index + 1 < this.s.tracks.length) this.jump(this.s.index + 1) })
      } else if (!manual) {
        this.set({ playing: false })
      }
      return
    }
    if (i === this.s.index) {
      this.seek(0)
      this.resume()
      return
    }
    this.jump(i)
  }

  private load(): void {
    const t = this.current
    if (!t) return
    this.audioId = ''
    this.set({ loading: true })
    this.audio.preload = isLow() ? 'metadata' : 'auto' // a change applies from this track on
    this.audio.src = this.api.streamUrl(t.id)
    this.audioId = t.id
    this.resume()
  }

  private onError(): void {
    const t = this.current
    if (!t || !this.audio.src) return
    this.failures++
    // To the server log on a TV (MediaError.code: 1 aborted, 2 network, 3 decode, 4 source not supported).
    const e = this.audio.error
    rlog('audio', 'error ' + (e ? e.code + ' ' + (e.message || '') : '?') + ' id=' + t.id + ' ready=' + this.audio.readyState +
      ' net=' + this.audio.networkState + ' failures=' + this.failures, 'error')
    this.set({ playing: false, loading: false, error: 'Could not play "' + t.title + '"' })
    // Skip a broken track, but do not spin through a whole queue when the server is down.
    if (this.failures < 3) setTimeout(() => { if (this.current === t) this.advance(true) }, 1500)
  }

  /** Lets the server resolve the next track's stream while this one plays. */
  private prepareNext(): void {
    if (isLow()) return // low consumption: no preloading
    const n = this.s.tracks[this.s.index + 1]
    if (n && n.id !== this.prepared) {
      this.prepared = n.id
      this.api.prepare(n.id)
    }
  }

  /** Fetches more radio tracks when the queue runs low. */
  private topUp(then?: () => void): void {
    if (!this.radio || this.radioBusy || this.radioDone || !needsMore(this.s)) {
      if (then) then()
      return
    }
    this.radioBusy = true
    const seed = this.radio
    this.api.radio(seed, this.radioCont).then((r) => {
      this.radioBusy = false
      if (seed !== this.radio) return
      this.radioCont = r.continuation
      if (!r.continuation) this.radioDone = true
      this.set({ tracks: appendUnique(this.s.tracks, r.tracks) })
      this.prepareNext()
      if (then) then()
    }, () => {
      this.radioBusy = false
      if (then) then()
    })
  }

  // ---- system integration -------------------------------------------------------------

  /** Media Session: lock screen / system media controls and hardware media keys, where supported. */
  private setupMediaSession(): void {
    const ms = nav.mediaSession
    if (!ms) return
    const on = (action: string, fn: (d: { seekTime?: number }) => void) => {
      try { ms.setActionHandler(action, fn) } catch (e) { /* unsupported action */ }
    }
    on('play', () => this.resume())
    on('pause', () => this.pause())
    on('previoustrack', () => this.prev())
    on('nexttrack', () => this.next())
    on('seekto', (d) => { if (d.seekTime != null) this.seek(d.seekTime) })
  }

  private updateMediaSession(): void {
    const ms = nav.mediaSession
    const t = this.current
    const w = window as any
    if (!ms || !t || typeof w.MediaMetadata !== 'function') return
    try {
      ms.metadata = new w.MediaMetadata({
        title: t.title,
        artist: artistNames(t),
        album: t.album ? t.album.name : '',
        artwork: t.thumb ? [{ src: this.api.img(t.thumb, 512), sizes: artPx(512) + 'x' + artPx(512), type: 'image/jpeg' }] : [],
      })
    } catch (e) {
      // not fatal
    }
  }
}

export function artistNames(t: Track): string {
  return t.artists.map((a) => a.name).join(', ')
}
