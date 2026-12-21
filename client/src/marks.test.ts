import { beforeEach, describe, expect, it } from 'vitest'
import { resetAccount, setRating, knownRating } from './account'
import type { Marks } from './api'
import { batches, isInPlaylist, isLiked, markInPlaylist, mergeMarks, onMarksChange, requestMarks, resetMarks } from './marks'

beforeEach(() => {
  resetAccount()
  resetMarks()
})

/** An Api whose answers the test settles by hand. */
function fakeApi() {
  const calls: Array<{ ids: string[]; resolve(m: Marks): void; reject(e: Error): void }> = []
  return {
    calls,
    marks(ids: string[]): Promise<Marks> {
      return new Promise((resolve, reject) => calls.push({ ids, resolve, reject }))
    },
  }
}

const tick = () => new Promise((r) => setTimeout(r, 0))

describe('marks', () => {
  it('splits new ids into batches, skipping known and repeated ones', () => {
    expect(batches(['a', 'b', 'a', 'c', 'd', 'e'], { b: true }, 2)).toEqual([['a', 'c'], ['d', 'e']])
    expect(batches(['', 'a'], { a: true }, 2)).toEqual([])
  })

  it('merges answers: liked seeds the rating, playlist marks show', () => {
    mergeMarks(['a', 'b', 'c'], { liked: ['a'], inPlaylist: ['a', 'b'] })
    expect(isLiked('a')).toBe(true)
    expect(knownRating('a')).toBe('like')
    expect(isLiked('b')).toBe(false)
    expect(knownRating('b')).toBeUndefined() // not liked is not "none": it may be disliked
    expect(isInPlaylist('b')).toBe(true)
    expect(isInPlaylist('c')).toBe(false)
  })

  it('a rating set in the app wins over the server answer', () => {
    mergeMarks(['a'], { liked: ['a'], inPlaylist: [] })
    setRating('a', 'none')
    expect(isLiked('a')).toBe(false)
    setRating('x', 'like')
    expect(isLiked('x')).toBe(true)
  })

  it('asks once per song, retries after a failure, and drops answers after a reset', async () => {
    const api = fakeApi()
    requestMarks(api, ['a', 'b'])
    requestMarks(api, ['a', 'b', 'c'])
    expect(api.calls.map((c) => c.ids)).toEqual([['a', 'b'], ['c']])
    api.calls[1].reject(new Error('down'))
    await tick()
    requestMarks(api, ['c'])
    expect(api.calls.length).toBe(3)

    resetMarks()
    api.calls[0].resolve({ liked: ['a'], inPlaylist: [] })
    await tick()
    expect(isLiked('a')).toBe(false) // the old account's answer
  })

  it('marks a song added to a playlist at once and tells listeners', () => {
    let n = 0
    const off = onMarksChange(() => n++)
    markInPlaylist('z')
    markInPlaylist('z')
    off()
    expect(isInPlaylist('z')).toBe(true)
    expect(n).toBe(1)
  })
})
