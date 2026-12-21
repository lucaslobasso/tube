// The server's YouTube Music account, as the client sees it: signed in or not (from /api/info and
// the X-Tube-Account header), the account name, and the ratings (like / dislike) the user set.
// The Google sign-in lives on the server; the client only starts it and shows the code to enter.

import { useEffect, useState } from 'preact/hooks'
import type { AccountState, AccountStatus, Api, Info, Rating } from './api'

/** Whether the server has Google sign-in configured (from /api/info or /api/account). */
let loginAvailable = false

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
  loginAvailable = !!info.accountLogin
  set({ state: info.account || 'anonymous', name: info.account === 'signedIn' && info.accountName ? info.accountName : '' })
}

/** From /api/account (or the login / logout answers). */
export function setAccountFromStatus(st: AccountStatus): void {
  loginAvailable = !!st.loginAvailable
  set({ state: st.state || 'anonymous', name: st.state === 'signedIn' && st.name ? st.name : '' })
}

/** Asks the server for the account state, so Settings, Home and the Library tab follow a live sign-in. */
export function refreshAccount(api: Api): Promise<AccountStatus> {
  return api.accountStatus().then((st) => { setAccountFromStatus(st); return st })
}

/** Whether the server can sign in with Google. */
export function isLoginAvailable(): boolean {
  return loginAvailable
}

/** "2:05" style countdown to a unix-seconds expiry; '' once it passed. */
export function formatCountdown(expiresAt: number, nowMs: number): string {
  const left = Math.ceil(expiresAt - nowMs / 1000)
  if (left <= 0) return ''
  const sec = left % 60
  return Math.floor(left / 60) + ':' + (sec < 10 ? '0' : '') + sec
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
  loginAvailable = false
  expiredToastShown = false
  ratings = {}
}

/** The Settings line for the account. */
export function accountLabel(a: AccountInfo): string {
  if (a.state === 'signedIn') return a.name ? 'Signed in as ' + a.name : 'Signed in'
  if (a.state === 'pending') return 'Waiting for sign-in…'
  if (a.state === 'expired') return 'Sign-in expired — sign in again'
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

/** Called whenever a rating changes (marks on song rows follow likes). */
export function onRatingChange(fn: () => void): () => void {
  ratingListeners.push(fn)
  return () => {
    const i = ratingListeners.indexOf(fn)
    if (i >= 0) ratingListeners.splice(i, 1)
  }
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
