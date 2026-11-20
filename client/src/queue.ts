// Pure queue logic, kept apart from the audio element so it can be tested.

import type { Track } from './api'

export type Repeat = 'off' | 'all' | 'one'

export interface QueueState {
  tracks: Track[]
  index: number
  repeat: Repeat
}

/** The index to play after the current track ends, or -1 to stop. `manual` is a press of Next. */
export function nextIndex(q: QueueState, manual: boolean): number {
  if (q.tracks.length === 0) return -1
  if (q.repeat === 'one' && !manual) return q.index
  if (q.index + 1 < q.tracks.length) return q.index + 1
  return q.repeat === 'all' ? 0 : -1
}

/** Previous: restart the track if it has played a few seconds, otherwise go back one. */
export function prevIndex(q: QueueState, position: number): number {
  if (position > 3) return q.index
  if (q.index > 0) return q.index - 1
  return q.repeat === 'all' && q.tracks.length > 0 ? q.tracks.length - 1 : q.index
}

/** Fisher-Yates over a copy. `random` is injectable for tests. */
export function shuffled<T>(items: T[], random: () => number = Math.random): T[] {
  const a = items.slice()
  for (let i = a.length - 1; i > 0; i--) {
    const j = Math.floor(random() * (i + 1))
    const t = a[i]
    a[i] = a[j]
    a[j] = t
  }
  return a
}

/** Shuffles what comes after the current track; what was played stays where it is. */
export function shuffleUpcoming(q: QueueState, random?: () => number): Track[] {
  const head = q.tracks.slice(0, q.index + 1)
  return head.concat(shuffled(q.tracks.slice(q.index + 1), random))
}

/** Adds radio tracks, skipping any already in the queue (the radio starts with its seed track). */
export function appendUnique(tracks: Track[], more: Track[]): Track[] {
  const seen: { [id: string]: boolean } = {}
  for (let i = 0; i < tracks.length; i++) seen[tracks[i].id] = true
  const out = tracks.slice()
  for (let i = 0; i < more.length; i++) {
    if (!seen[more[i].id]) {
      seen[more[i].id] = true
      out.push(more[i])
    }
  }
  return out
}

/** True when the queue is close enough to its end that the radio should fetch more. */
export function needsMore(q: QueueState): boolean {
  return q.repeat === 'off' && q.tracks.length - q.index <= 3
}
