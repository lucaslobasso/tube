// Low consumption mode: one reactive flag, read by the API (stream quality), the player
// (preload) and the art sizes. Turning it on or off never touches what is playing now.

import { useEffect, useState } from 'preact/hooks'
import { loadLowMode, saveLowMode } from './store'

let low = loadLowMode()
let report: (on: boolean) => void = () => undefined
/** Where a user change is reported (the Windows host, so its tray stays in step). */
export function setLowReporter(fn: (on: boolean) => void): void {
  report = fn
}

const listeners: Array<(on: boolean) => void> = []

export function isLow(): boolean {
  return low
}

/** `fromHost`: the Windows app asked for it (it already knows, so nothing is reported back). */
export function setLow(on: boolean, fromHost?: boolean): void {
  if (on === low) return
  low = on
  saveLowMode(on)
  if (!fromHost) report(on)
  for (const fn of listeners.slice()) fn(on)
}

export function onLowChange(fn: (on: boolean) => void): () => void {
  listeners.push(fn)
  return () => {
    const i = listeners.indexOf(fn)
    if (i >= 0) listeners.splice(i, 1)
  }
}

/** The current flag as component state. */
export function useLow(): boolean {
  const [on, setOn] = useState(low)
  useEffect(() => {
    setOn(low)
    return onLowChange(setOn)
  }, [])
  return on
}

/**
 * The one place that shrinks art in low mode. Rows and the player bar (120) stay; big Now
 * playing art goes to 300; everything else is halved (tiles 300 to 150, 400 to 200, Media Session 512 to 256).
 */
export function artPx(px: number): number {
  if (!low || px <= 120) return px
  if (px === 720) return 300
  return Math.round(px / 2)
}
