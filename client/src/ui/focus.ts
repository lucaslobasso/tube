// Remote-control navigation. Anything with a `data-f` attribute can take focus; pressing an
// arrow moves to the nearest such element in that direction, judged by position on screen.
// No per-screen wiring is needed. The shell nav (transit-ui <Nav>) joins the app's single base
// scope through transit-ui focus-shell: Left / Down enters it on the current tab, Right / Up
// returns to where focus was.

import { closestWith, entryTarget, inReach, isBaseScope, moveTargets, rememberMainFocus, shellCandidates, shellMove } from './transit/src/focus-shell'
import type { Dir } from './transit/src/focus-shell'

export type { Dir }

export interface Box {
  left: number
  top: number
  right: number
  bottom: number
}

/**
 * Picks the box to move to from `from`, or -1. Sideways moves stay in the same row (the
 * boxes must overlap vertically); up and down prefer what is straight above or below.
 */
export function pickNext(from: Box, boxes: Box[], dir: Dir): number {
  const horizontal = dir === 'left' || dir === 'right'
  const fromMid = horizontal ? (from.left + from.right) / 2 : (from.top + from.bottom) / 2
  let best = -1
  let bestScore = Infinity

  for (let i = 0; i < boxes.length; i++) {
    const b = boxes[i]
    const mid = horizontal ? (b.left + b.right) / 2 : (b.top + b.bottom) / 2
    const ahead = dir === 'right' || dir === 'down' ? mid > fromMid + 1 : mid < fromMid - 1
    if (!ahead) continue

    // Distance along the direction of travel, edge to edge.
    let along: number
    if (dir === 'right') along = b.left - from.right
    else if (dir === 'left') along = from.left - b.right
    else if (dir === 'down') along = b.top - from.bottom
    else along = from.top - b.bottom
    if (along < 0) along = 0

    // How far off to the side it is; zero when the two overlap on the other axis.
    let across: number
    if (horizontal) across = Math.max(0, b.top - from.bottom, from.top - b.bottom)
    else across = Math.max(0, b.left - from.right, from.left - b.right)
    if (horizontal && across > 0) continue

    // When several boxes overlap, the one whose near edge lines up best wins.
    const align = horizontal ? Math.abs(b.top - from.top) : Math.abs(b.left - from.left)
    const score = along * 10 + across * 30 + align
    if (score < bestScore) {
      bestScore = score
      best = i
    }
  }
  return best
}

const scopes: HTMLElement[] = []

/** The part of the page that navigation is currently confined to (a screen, or a menu). */
export function currentScope(): HTMLElement | null {
  return scopes.length ? scopes[scopes.length - 1] : null
}

export function pushScope(el: HTMLElement): void {
  scopes.push(el)
}

export function popScope(el: HTMLElement): void {
  const i = scopes.lastIndexOf(el)
  if (i >= 0) scopes.splice(i, 1)
}

function focusables(scope: HTMLElement): HTMLElement[] {
  const all = scope.querySelectorAll('[data-f]')
  const out: HTMLElement[] = []
  for (let i = 0; i < all.length; i++) {
    const el = all[i] as HTMLElement
    if (el.offsetWidth > 0 || el.offsetHeight > 0) out.push(el)
  }
  return out
}

export function focused(): HTMLElement | null {
  const scope = currentScope()
  const a = document.activeElement as HTMLElement | null
  if (!scope || !a || a === document.body) return null
  const holder = a.hasAttribute('data-f') ? a : (a.closest('[data-f]') as HTMLElement | null)
  return holder && inReach(holder, scope, isBaseScope(scope)) ? holder : null
}

/** Scrolls the containers around `el` so it is fully on screen. */
function reveal(el: HTMLElement): void {
  const row = el.closest('[data-hscroll]') as HTMLElement | null
  if (row) {
    const r = row.getBoundingClientRect()
    const e = el.getBoundingClientRect()
    const pad = r.width * 0.04
    if (e.left < r.left + pad) row.scrollLeft += e.left - r.left - pad
    else if (e.right > r.right - pad) row.scrollLeft += e.right - r.right + pad
  }
  const page = el.closest('[data-vscroll]') as HTMLElement | null
  if (page) {
    const r = page.getBoundingClientRect()
    const e = el.getBoundingClientRect()
    // Keep the focused element around the middle, so the next row is always in view.
    const target = r.top + (r.height - e.height) * 0.45
    if (Math.abs(e.top - target) > 4) page.scrollTop += e.top - target
  }
}

export function focusEl(el: HTMLElement | null): boolean {
  if (!el) return false
  el.focus()
  reveal(el)
  rememberMainFocus(el)
  return true
}

/** Focuses the element marked as the starting point (`data-f-first`), else the first one. */
export function focusFirst(): boolean {
  const scope = currentScope()
  if (!scope) return false
  const preferred = scope.querySelector('[data-f-first]') as HTMLElement | null
  if (preferred && (preferred.offsetWidth > 0 || preferred.offsetHeight > 0)) return focusEl(preferred)
  const list = focusables(scope)
  return focusEl(list.length ? list[0] : null)
}

export function focusKey(key: string): boolean {
  const scope = currentScope()
  if (!scope) return false
  return focusEl(scope.querySelector('[data-fk="' + key + '"]') as HTMLElement | null)
}

/** Makes sure something in the current scope has focus. */
export function ensureFocus(): void {
  if (!focused()) focusFirst()
}

export function move(dir: Dir): boolean {
  const scope = currentScope()
  if (!scope) return false
  const from = focused()
  if (!from) {
    // After using the mouse nothing holds focus: start from what was clicked last, if it is still there.
    const a = anchor
    anchor = null
    if (a && a.isConnected && (a.offsetWidth > 0 || a.offsetHeight > 0) && inReach(a, scope, isBaseScope(scope))) return focusEl(a)
    return focusFirst()
  }
  const next = shellMove(from, dir, scope, isBaseScope(scope), pickNext)
  return next ? focusEl(downPastEnd(from, next, dir, scope)) : false
}

/**
 * Down from a scrolling screen already at its end: a candidate below the scroller's visible
 * area (clipped rows of a long list) must not win over the mini player and the tab bar, which
 * lie outside it. Up/Down along the rail is kept in the rail by transit-ui (keepInGroup).
 */
function downPastEnd(from: HTMLElement, next: HTMLElement, dir: Dir, scope: HTMLElement): HTMLElement {
  const sc = dir === 'down' ? (closestWith(from, 'data-vscroll') as HTMLElement | null) : null
  if (!sc || !sc.contains(next) || sc.scrollTop + sc.clientHeight < sc.scrollHeight - 2) return next
  if (next.getBoundingClientRect().top < sc.getBoundingClientRect().bottom - 1) return next
  const outside = shellCandidates(scope, isBaseScope(scope)).filter((el) => el !== from && !sc.contains(el))
  const targets = moveTargets(from, outside, dir)
  const i = pickNext(from.getBoundingClientRect(), targets.map((t) => t.box), dir)
  return i < 0 ? next : entryTarget(from, targets[i].el)
}

let anchor: HTMLElement | null = null

/** Remembers the element the mouse last used, so the next arrow key starts there. */
export function setPointerAnchor(el: HTMLElement | null): void {
  anchor = el
}

/**
 * Keys mode: focus rings show and screens move focus on their own. Always on the TV; on a
 * computer after an arrow key, until the mouse is used again.
 */
export function keysMode(): boolean {
  return document.documentElement.classList.contains('keys')
}
