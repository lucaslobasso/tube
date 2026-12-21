// The bar at the bottom, plus the pieces Now Playing shares with it.

import { useEffect, useRef, useState } from 'preact/hooks'
import { isTizen } from '../platform'
import { artistNames } from '../player'
import type { Player, PlayerState } from '../player'
import type { Track } from '../api'
import { useAccount, useRating } from '../account'
import { useApp, useKeys } from './app'
import { Art, ErrorText, Icon, clock } from './components'
import type { IconName } from './components'
import { focused } from './focus'
import { LIKE_ICON, LIKED_ICON, openPlaylistPicker, useRate } from './overlays'

export function usePlayerState(): PlayerState {
  const { player } = useApp()
  const [s, setS] = useState(player.state)
  useEffect(() => player.subscribe(setS), [player])
  return s
}

// ---- sliders ----------------------------------------------------------------------------

/**
 * Pointer input for a horizontal slider: press and drag report a share (0..1) of the width.
 * Pointer events with capture, so the drag keeps going outside the element.
 */
function onSlidePointer(e: PointerEvent, report: (share: number) => void): void {
  const el = e.currentTarget as HTMLElement
  const share = (x: number) => {
    const r = el.getBoundingClientRect()
    return r.width > 0 ? Math.max(0, Math.min(1, (x - r.left) / r.width)) : 0
  }
  report(share(e.clientX))
  try { el.setPointerCapture(e.pointerId) } catch (err) { /* old engines */ }
  const onMove = (m: PointerEvent) => report(share(m.clientX))
  const onUp = () => {
    el.removeEventListener('pointermove', onMove)
    el.removeEventListener('pointerup', onUp)
    el.removeEventListener('pointercancel', onUp)
  }
  el.addEventListener('pointermove', onMove)
  el.addEventListener('pointerup', onUp)
  el.addEventListener('pointercancel', onUp)
}

/** Left / Right on the focused slider `fk` call `step`. */
function useSliderKeys(fk: string, active: boolean, step: (dir: -1 | 1) => void): void {
  useKeys((a) => {
    if (a !== 'left' && a !== 'right') return false
    const f = focused()
    if (!f || f.getAttribute('data-fk') !== fk) return false
    step(a === 'left' ? -1 : 1)
    return true
  }, active)
}

/**
 * Time position. Updated straight in the DOM on each timeupdate: re-rendering four times a
 * second would be wasted work on a TV.
 */
function useTimeline(player: Player, paint: (share: number, pos: number, dur: number) => void): void {
  const ref = useRef(paint)
  ref.current = paint
  useEffect(() => {
    const a = player.audio
    const update = () => {
      const d = player.duration()
      const p = player.position()
      ref.current(d > 0 ? Math.min(1, p / d) : 0, p, d)
    }
    update()
    const events = ['timeupdate', 'durationchange', 'seeked', 'emptied', 'loadedmetadata']
    for (let i = 0; i < events.length; i++) a.addEventListener(events[i], update)
    return () => { for (let i = 0; i < events.length; i++) a.removeEventListener(events[i], update) }
  }, [player])
}

/**
 * Seek slider with times. Focusable (`data-fk="seek"`): Left / Right skip 10 seconds; a click
 * or drag jumps there.
 */
export function SeekBar(props: { active: boolean; first?: boolean }) {
  const { player } = useApp()
  const fill = useRef<HTMLDivElement>(null)
  const thumb = useRef<HTMLDivElement>(null)
  const pos = useRef<HTMLSpanElement>(null)
  const dur = useRef<HTMLSpanElement>(null)
  useTimeline(player, (share, p, d) => {
    if (fill.current) fill.current.style.transform = 'scaleX(' + share + ')'
    if (thumb.current) thumb.current.style.left = share * 100 + '%'
    if (pos.current) pos.current.textContent = clock(p)
    if (dur.current) dur.current.textContent = d > 0 ? clock(d) : '-:--'
  })
  useSliderKeys('seek', props.active, (dir) => player.skipBy(dir * 10))
  const seekTo = (share: number) => {
    const d = player.duration()
    if (d > 0) player.seek(share * d)
  }
  return (
    <div class="seek">
      <div
        class="slider-custom seek-slider"
        data-f=""
        data-fk="seek"
        data-f-first={props.first ? '' : undefined}
        tabIndex={-1}
        role="slider"
        aria-label="Seek"
        onPointerDown={(e) => onSlidePointer(e, seekTo)}
      >
        <div class="slider-track"><div class="slider-fill seek-fill" ref={fill} /></div>
        <div class="slider-thumb" ref={thumb} />
      </div>
      <div class="seek-times tnum">
        <span ref={pos}>0:00</span>
        <span ref={dur}>-:--</span>
      </div>
    </div>
  )
}

/** The thin line along the top of the player bar; click or drag to seek (not a d-pad stop). */
function BarProgress() {
  const { player } = useApp()
  const fill = useRef<HTMLDivElement>(null)
  useTimeline(player, (share) => {
    if (fill.current) fill.current.style.transform = 'scaleX(' + share + ')'
  })
  return (
    <div
      class="bar-progress"
      onPointerDown={(e) => onSlidePointer(e, (share) => {
        const d = player.duration()
        if (d > 0) player.seek(share * d)
      })}
    >
      <div class="progress"><div class="progress-fill seek-fill" ref={fill} /></div>
    </div>
  )
}

function volumeIcon(v: number): IconName {
  return v <= 0 ? 'volume-mute' : v < 0.34 ? 'volume-0' : v < 0.67 ? 'volume-1' : 'volume-2'
}

/** Volume: a focusable slider (Left / Right by 5%), and a mute toggle. Not on the TV (its own volume rules). */
export function Volume(props: { active: boolean }) {
  const { player } = useApp()
  const a = player.audio
  const [v, setV] = useState(player.volume)
  const before = useRef(player.volume || 0.5)
  useEffect(() => {
    const on = () => setV(player.volume)
    a.addEventListener('volumechange', on)
    return () => a.removeEventListener('volumechange', on)
  }, [a, player])
  const set = (n: number) => {
    player.setVolume(n)
    if (player.volume > 0) before.current = player.volume
    setV(player.volume)
  }
  useSliderKeys('volume', props.active, (dir) => set(player.volume + dir * 0.05))
  const pct = Math.round(v * 100)
  return (
    <div class="volume">
      <Ctl icon={volumeIcon(v)} title={v > 0 ? 'Mute' : 'Unmute'} small onClick={() => set(player.volume > 0 ? 0 : before.current)} />
      <div
        class="slider-custom volume-slider"
        data-f=""
        data-fk="volume"
        tabIndex={-1}
        role="slider"
        aria-label="Volume"
        aria-valuemin={0}
        aria-valuemax={100}
        aria-valuenow={pct}
        title={'Volume ' + pct + '%'}
        onPointerDown={(e) => onSlidePointer(e, set)}
      >
        <div class="slider-track"><div class="slider-fill" style={{ width: pct + '%' }} /></div>
        <div class="slider-thumb" style={{ left: pct + '%' }} />
      </div>
    </div>
  )
}

// ---- buttons ----------------------------------------------------------------------------

export function PlayButton(props: { s: PlayerState; large?: boolean; first?: boolean; disabled?: boolean }) {
  const { player } = useApp()
  return (
    <button
      type="button"
      class={'btn btn-icon btn-primary ctl ctl-play' + (props.large ? ' ctl-large' : '')}
      data-f={props.disabled ? undefined : ''}
      data-f-first={props.first ? '' : undefined}
      tabIndex={-1}
      aria-disabled={props.disabled ? 'true' : undefined}
      title={props.s.playing ? 'Pause' : 'Play'}
      aria-label={props.s.playing ? 'Pause' : 'Play'}
      onClick={() => { if (!props.disabled) player.toggle() }}
    >
      {props.s.loading ? <span class="spinner spinner-sm" /> : <Icon name={props.s.playing ? 'pause' : 'play'} />}
    </button>
  )
}

export function Ctl(props: { icon: IconName; title: string; onClick(): void; on?: boolean; disabled?: boolean; small?: boolean }) {
  return (
    <button
      type="button"
      class={'btn btn-icon btn-ghost ctl' + (props.small ? ' btn-sm' : '') + (props.on ? ' ctl-on' : '')}
      data-f={props.disabled ? undefined : ''}
      tabIndex={-1}
      aria-disabled={props.disabled ? 'true' : undefined}
      aria-pressed={props.on === undefined ? undefined : props.on}
      title={props.title}
      aria-label={props.title}
      onClick={() => { if (!props.disabled) props.onClick() }}
    >
      <Icon name={props.icon} />
    </button>
  )
}

/** Like / Unlike for the playing song (signed in). Shared by the bar and Now playing. */
export function LikeButton(props: { track: Track | null; disabled?: boolean }) {
  const { api } = useApp()
  const t = props.track
  const rating = useRating(t ? t.id : undefined, (id) => api.likeStatus(id).then((r) => r.rating))
  const doRate = useRate()
  const on = rating === 'like'
  return (
    <Ctl icon={on ? LIKED_ICON : LIKE_ICON} title={on ? 'Liked (press to undo)' : 'Like'} on={on} disabled={props.disabled || !t}
      onClick={() => { if (t) doRate(t.id, 'like') }} />
  )
}

// ---- the bar ----------------------------------------------------------------------------

/**
 * Always shown, always the same height (the content is laid out around it): the playing track,
 * or a quiet "Nothing playing" state. The track area opens Now playing.
 */
export function PlayerBar() {
  const { player, nav } = useApp()
  const s = usePlayerState()
  const t = s.index >= 0 ? s.tracks[s.index] : null
  const empty = !t
  // Signed in: Add to playlist left of Previous, Like right of Next.
  const signedIn = useAccount().state === 'signedIn'
  return (
    <footer class={'bar glass-bar' + (empty ? ' bar-empty' : '')} aria-label="Player">
      {empty ? <div class="bar-progress" /> : <BarProgress />}
      <div class="bar-row">
        {t ? (
          <div class="bar-track" data-f="" tabIndex={-1} onClick={() => nav.push({ name: 'now' })} title="Open Now playing">
            <Art src={t.thumb} px={120} class="bar-art" />
            <div class="bar-text">
              <div class="bar-title">{t.title}</div>
              <div class="bar-sub">{s.error ? <ErrorText text={s.error} /> : artistNames(t)}</div>
            </div>
          </div>
        ) : (
          <div class="bar-track">
            <div class="art bar-art bar-art-empty"><Icon name="music" class="art-fallback" /></div>
            <div class="bar-text">
              <div class="bar-title">Nothing playing</div>
              <div class="bar-sub">{s.loading ? 'Starting the radio...' : s.error ? <ErrorText text={s.error} /> : 'Pick a song from Home or Search'}</div>
            </div>
          </div>
        )}
        <div class="bar-ctl">
          {signedIn ? <span class="bar-add"><Ctl icon="playlist-add" title="Add to playlist" disabled={empty} onClick={() => { if (t) openPlaylistPicker(t) }} /></span> : null}
          <span class="bar-prev"><Ctl icon="skip-previous" title="Previous" disabled={empty} onClick={() => player.prev()} /></span>
          <PlayButton s={s} disabled={empty && !s.loading} />
          <Ctl icon="skip-next" title="Next" disabled={empty} onClick={() => player.next()} />
          {signedIn ? <LikeButton track={t} disabled={empty} /> : null}
        </div>
        <div class="bar-end">
          {isTizen || empty ? null : <Volume active />}
        </div>
      </div>
    </footer>
  )
}
