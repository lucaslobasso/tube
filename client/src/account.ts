// The server's YouTube Music account, as the client sees it: signed in or not (from /api/info and
// the X-Tube-Account header), the account name, and the ratings (like / dislike) the user set.
// The cookies stay on the server; the client never sees them.

import { useEffect, useState } from 'preact/hooks'
import type { AccountState, Info, Rating } from './api'

export interface AccountInfo {
  state: AccountState
  name: string
}

let current: AccountInfo = { state: 'anonymous', name: '' }
const listeners: Array<(a: AccountInfo) => void> = []
let expiredToastShown = false

export function account(): AccountInfo {
  return current
}

function set(next: AccountInfo): void {
  if (next.state === current.state && next.name === current.name) return
  current = next
  for (const fn of listeners.slice()) fn(next)
}

/** From /api/info. Servers older than the account feature report nothing: anonymous. */
export function setAccountFromInfo(info: Info): void {
  set({ state: info.account || 'anonymous', name: info.account === 'signedIn' && info.accountName ? info.accountName : '' })
}

/** A server answer said the sign-in expired. */
export function markExpired(): void {
  set({ state: 'expired', name: '' })
}

export function onAccountChange(fn: (a: AccountInfo) => void): () => void {
  listeners.push(fn)
  return () => {
    const i = listeners.indexOf(fn)
    if (i >= 0) listeners.splice(i, 1)
  }
}

export function useAccount(): AccountInfo {
  const [a, setA] = useState(current)
  useEffect(() => {
    setA(current)
    return onAccountChange(setA)
  }, [])
  return a
}

/** True once per session, the first time the account is seen expired. */
export function takeExpiredToast(state: AccountState): boolean {
  if (state !== 'expired' || expiredToastShown) return false
  expiredToastShown = true
  return true
}

/** For tests. */
export function resetAccount(): void {
  current = { state: 'anonymous', name: '' }
  expiredToastShown = false
  ratings = {}
}

/** The Settings line for the account. */
export function accountLabel(a: AccountInfo): string {
  if (a.state === 'signedIn') return a.name ? 'Signed in as ' + a.name : 'Signed in'
  if (a.state === 'expired') return 'Sign-in expired'
  return 'Anonymous'
}

/** Pressing Like on a liked song (or Dislike on a disliked one) takes the rating back. */
export function nextRating(currentRating: Rating, pressed: 'like' | 'dislike'): Rating {
  return currentRating === pressed ? 'none' : pressed
}

// ---- ratings, set optimistically ----------------------------------------------------------------

let ratings: { [id: string]: Rating } = {}
const ratingListeners: Array<() => void> = []

export function knownRating(id: string): Rating | undefined {
  return Object.prototype.hasOwnProperty.call(ratings, id) ? ratings[id] : undefined
}

export function setRating(id: string, r: Rating): void {
  if (ratings[id] === r) return
  ratings[id] = r
  for (const fn of ratingListeners.slice()) fn()
}

/** The rating of `id` as component state: known locally, or asked once from the server via `load`. */
export function useRating(id: string | undefined, load: (id: string) => Promise<Rating>): Rating | undefined {
  const [, bump] = useState(0)
  useEffect(() => {
    const fn = () => bump((n) => n + 1)
    ratingListeners.push(fn)
    return () => {
      const i = ratingListeners.indexOf(fn)
      if (i >= 0) ratingListeners.splice(i, 1)
    }
  }, [])
  useEffect(() => {
    if (!id || knownRating(id) !== undefined) return
    let live = true
    load(id).then((r) => { if (live && knownRating(id) === undefined) setRating(id, r) }, () => undefined)
    return () => { live = false }
  }, [id])
  return id ? knownRating(id) : undefined
}

/**
 * Rates a song: shows the new rating at once and puts the old one back if the server refuses.
 * Resolves with an error message, or '' on success.
 */
export function rate(id: string, pressed: 'like' | 'dislike', send: (id: string, r: Rating) => Promise<unknown>): Promise<string> {
  const before = knownRating(id) || 'none'
  const next = nextRating(before, pressed)
  setRating(id, next)
  return send(id, next).then(() => '', (e: Error) => {
    setRating(id, before)
    return e.message || 'Could not save the rating'
  })
}
