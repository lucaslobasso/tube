// Song-row marks (signed in): a heart when the song is liked, a playlist mark when it is in one of the
// account's own playlists. The server keeps the index (GET /api/marks); the client asks once per song,
// in batches of up to 200, and merges the answers. Likes set here (account.ts ratings) win over the
// server's answer, and songs added to a playlist are marked at once.
// Tizen 5.0 (Chromium 63) safe: no modern built-ins.

import { useEffect, useState } from 'preact/hooks'
import type { Marks } from './api'
import { knownRating, onRatingChange, setRating } from './account'

export const MARKS_BATCH = 200

/** The slice of Api the marks need. */
export interface MarksApi {
  marks(ids: string[]): Promise<Marks>
}

let liked: { [id: string]: boolean } = {}
let inList: { [id: string]: boolean } = {}
/** Asked (or being asked) already: never asked twice. */
let asked: { [id: string]: boolean } = {}
let generation = 0
const listeners: Array<() => void> = []

function changed(): void {
  for (const fn of listeners.slice()) fn()
}

export function onMarksChange(fn: () => void): () => void {
  listeners.push(fn)
  return () => {
    const i = listeners.indexOf(fn)
    if (i >= 0) listeners.splice(i, 1)
  }
}

/** Liked: a rating set in this session wins, else what the server said. */
export function isLiked(id: string): boolean {
  const r = knownRating(id)
  if (r !== undefined) return r === 'like'
  return !!liked[id]
}

export function isInPlaylist(id: string): boolean {
  return !!inList[id]
}

/** A song was just added to a playlist through Tube. */
export function markInPlaylist(id: string): void {
  if (inList[id]) return
  inList[id] = true
  changed()
}

/** The ids not asked yet, split into batches of `size`. */
export function batches(ids: string[], seen: { [id: string]: boolean }, size: number): string[][] {
  const out: string[][] = []
  const fresh: { [id: string]: boolean } = {}
  let cur: string[] = []
  for (const id of ids) {
    if (!id || seen[id] || fresh[id]) continue
    fresh[id] = true
    cur.push(id)
    if (cur.length === size) {
      out.push(cur)
      cur = []
    }
  }
  if (cur.length) out.push(cur)
  return out
}

/** Merges a server answer for `ids`. A liked song also seeds its rating, so Now playing needs no extra call. */
export function mergeMarks(ids: string[], m: Marks): void {
  for (const id of ids) asked[id] = true
  for (const id of m.liked || []) {
    liked[id] = true
    if (knownRating(id) === undefined) setRating(id, 'like')
  }
  for (const id of m.inPlaylist || []) inList[id] = true
  changed()
}

/** Asks the server about the songs not asked yet. Failures are quiet (the marks just do not show) and retried later. */
export function requestMarks(api: MarksApi, ids: string[]): void {
  const gen = generation
  for (const batch of batches(ids, asked, MARKS_BATCH)) {
    for (const id of batch) asked[id] = true
    api.marks(batch).then(
      (m) => { if (gen === generation) mergeMarks(batch, m) },
      () => { if (gen === generation) for (const id of batch) delete asked[id] },
    )
  }
}

/** Forgets everything (sign-in or sign-out: another account's marks must not show). */
export function resetMarks(): void {
  liked = {}
  inList = {}
  asked = {}
  generation++
  changed()
}

/** Re-renders the caller when marks or ratings change, and asks for the marks of `ids` while `on`. */
export function useMarks(api: MarksApi, ids: string[], on: boolean): void {
  const [, bump] = useState(0)
  useEffect(() => {
    const fn = () => bump((n) => n + 1)
    const a = onMarksChange(fn)
    const b = onRatingChange(fn)
    return () => { a(); b() }
  }, [])
  const key = on ? ids.join(',') : ''
  useEffect(() => {
    if (on && ids.length) requestMarks(api, ids)
  }, [key])
}
