import { describe, expect, it } from 'vitest'
import type { Track } from './api'
import { normalizeServer, thumb } from './api'
import { appendUnique, needsMore, nextIndex, prevIndex, shuffleUpcoming, shuffled } from './queue'
import type { QueueState } from './queue'

const t = (id: string): Track => ({ id, title: id, artists: [], duration: 0, thumb: '' })
const q = (n: number, index: number, repeat: QueueState['repeat'] = 'off'): QueueState => {
  const tracks: Track[] = []
  for (let i = 0; i < n; i++) tracks.push(t('t' + i))
  return { tracks, index, repeat }
}

describe('nextIndex', () => {
  it('advances, then stops at the end', () => {
    expect(nextIndex(q(3, 0), false)).toBe(1)
    expect(nextIndex(q(3, 2), false)).toBe(-1)
  })
  it('wraps with repeat all', () => expect(nextIndex(q(3, 2, 'all'), false)).toBe(0))
  it('repeats one track, unless Next was pressed', () => {
    expect(nextIndex(q(3, 1, 'one'), false)).toBe(1)
    expect(nextIndex(q(3, 1, 'one'), true)).toBe(2)
  })
  it('handles an empty queue', () => expect(nextIndex(q(0, -1), true)).toBe(-1))
})

describe('prevIndex', () => {
  it('restarts a track that has played a while', () => expect(prevIndex(q(3, 2), 10)).toBe(2))
  it('goes back near the start of a track', () => expect(prevIndex(q(3, 2), 1)).toBe(1))
  it('stays on the first track', () => expect(prevIndex(q(3, 0), 1)).toBe(0))
  it('wraps to the last track with repeat all', () => expect(prevIndex(q(3, 0, 'all'), 1)).toBe(2))
})

describe('shuffle', () => {
  it('keeps every item', () => {
    const s = shuffled([1, 2, 3, 4, 5])
    expect(s.slice().sort()).toEqual([1, 2, 3, 4, 5])
  })
  it('leaves played tracks and the current one in place', () => {
    const r = shuffleUpcoming(q(6, 2), () => 0)
    expect(r.slice(0, 3).map((x) => x.id)).toEqual(['t0', 't1', 't2'])
    expect(r.slice(3).map((x) => x.id).sort()).toEqual(['t3', 't4', 't5'])
  })
})

describe('radio helpers', () => {
  it('appends without duplicates', () => {
    expect(appendUnique([t('a'), t('b')], [t('b'), t('c'), t('c')]).map((x) => x.id)).toEqual(['a', 'b', 'c'])
  })
  it('asks for more near the end, not with repeat on', () => {
    expect(needsMore(q(10, 8))).toBe(true)
    expect(needsMore(q(10, 2))).toBe(false)
    expect(needsMore(q(10, 8, 'all'))).toBe(false)
  })
})

describe('normalizeServer', () => {
  it('adds scheme and default port', () => expect(normalizeServer('192.168.1.20')).toBe('http://192.168.1.20:7336'))
  it('keeps an explicit port', () => expect(normalizeServer('nas:8080/')).toBe('http://nas:8080'))
  it('keeps https and paths', () => expect(normalizeServer('https://music.example.com/tb/')).toBe('https://music.example.com/tb'))
  it('returns empty for blank input', () => expect(normalizeServer('  ')).toBe(''))
})

describe('thumb', () => {
  it('resizes googleusercontent images', () =>
    expect(thumb('https://lh3.googleusercontent.com/x=w544-h544-l90-rj', 120)).toBe('https://lh3.googleusercontent.com/x=w120-h120-l90-rj'))
  it('leaves other images alone', () => expect(thumb('https://i.ytimg.com/vi/a/hq.jpg', 120)).toBe('https://i.ytimg.com/vi/a/hq.jpg'))
})
