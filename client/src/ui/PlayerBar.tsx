// The bar at the bottom, plus the pieces Now Playing shares with it.

import { useEffect, useRef, useState } from 'preact/hooks'
import { isTizen } from '../platform'
import { artistNames } from '../player'
import type { PlayerState } from '../player'
import { useApp } from './app'
import { Art, Icon, clock } from './components'

export function usePlayerState(): PlayerState {
  const { player } = useApp()
  const [s, setS] = useState(player.state)
  useEffect(() => player.subscribe(setS), [player])
  return s
}

/**
 * Progress bar and times. Updated straight in the DOM on each timeupdate: re-rendering
 * four times a second would be wasted work on a TV.
 */
export function Progress(props: { focusable?: boolean; large?: boolean }) {
  const { player } = useApp()
  const fill = useRef<HTMLDivElement>(null)
  const pos = useRef<HTMLSpanElement>(null)
  const dur = useRef<HTMLSpanElement>(null)

  useEffect(() => {
    const a = player.audio
    const update = () => {
      const d = player.duration()
      const p = player.position()
      if (fill.current) fill.current.style.transform = 'scaleX(' + (d > 0 ? Math.min(1, p / d) : 0) + ')'
      if (pos.current) pos.current.textContent = clock(p)
      if (dur.current) dur.current.textContent = d > 0 ? clock(d) : '-:--'
    }
    update()
    const events = ['timeupdate', 'durationchange', 'seeked', 'emptied', 'loadedmetadata']
    for (let i = 0; i < events.length; i++) a.addEventListener(events[i], update)
    return () => { for (let i = 0; i < events.length; i++) a.removeEventListener(events[i], update) }
  }, [player])

  const onClick = (e: MouseEvent) => {
    const el = e.currentTarget as HTMLElement
    const r = el.getBoundingClientRect()
    const d = player.duration()
    if (d > 0 && r.width > 0) player.seek(((e.clientX - r.left) / r.width) * d)
  }

  return (
    <div class={'progress' + (props.large ? ' progress-large' : '')}>
      <span class="progress-time" ref={pos}>0:00</span>
      <div
        class="progress-bar"
        data-f={props.focusable ? '' : undefined}
        data-fk={props.focusable ? 'seek' : undefined}
        tabIndex={props.focusable ? -1 : undefined}
        onClick={onClick}
      >
        <div class="progress-fill" ref={fill} />
      </div>
      <span class="progress-time" ref={dur}>-:--</span>
    </div>
  )
}

export function PlayButton(props: { s: PlayerState; large?: boolean; first?: boolean }) {
  const { player } = useApp()
  return (
    <button
      type="button"
      class={'ctl ctl-play' + (props.large ? ' ctl-large' : '')}
      data-f=""
      data-f-first={props.first ? '' : undefined}
      tabIndex={-1}
      title={props.s.playing ? 'Pause' : 'Play'}
      onClick={() => player.toggle()}
    >
      {props.s.loading ? <div class="spinner spinner-small" /> : <Icon name={props.s.playing ? 'pause' : 'play'} />}
    </button>
  )
}

export function Ctl(props: { icon: string; title: string; onClick(): void; on?: boolean; badge?: string }) {
  return (
    <button
      type="button"
      class={'ctl' + (props.on ? ' ctl-on' : '')}
      data-f=""
      tabIndex={-1}
      title={props.title}
      onClick={props.onClick}
    >
      <Icon name={props.icon} />
      {props.badge ? <span class="ctl-badge">{props.badge}</span> : null}
    </button>
  )
}

function Volume() {
  const { player } = useApp()
  const [v, setV] = useState(player.audio.volume)
  return (
    <input
      class="volume"
      type="range"
      min="0"
      max="1"
      step="0.02"
      value={v}
      title="Volume"
      onInput={(e) => {
        const n = parseFloat((e.currentTarget as HTMLInputElement).value)
        player.audio.volume = n
        setV(n)
      }}
    />
  )
}

export function PlayerBar() {
  const { player, nav } = useApp()
  const s = usePlayerState()
  const t = s.index >= 0 ? s.tracks[s.index] : null
  if (!t) return null
  return (
    <footer class="bar">
      <Progress />
      <div class="bar-row">
        <div class="bar-track" data-f="" tabIndex={-1} onClick={() => nav.push({ name: 'now' })} title="Now playing">
          <Art src={t.thumb} px={120} class="bar-art" />
          <div class="bar-text">
            <div class="bar-title">{t.title}</div>
            <div class="bar-sub">{s.error ? <span class="error-text">{s.error}</span> : artistNames(t)}</div>
          </div>
        </div>
        <div class="bar-ctl">
          <Ctl icon="prev" title="Previous" onClick={() => player.prev()} />
          <PlayButton s={s} />
          <Ctl icon="next" title="Next" onClick={() => player.next()} />
        </div>
        <div class="bar-end">
          {isTizen ? null : <Volume />}
          <Ctl icon="queue" title="Now playing" onClick={() => nav.push({ name: 'now' })} />
        </div>
      </div>
    </footer>
  )
}
