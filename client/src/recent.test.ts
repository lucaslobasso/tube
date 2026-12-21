import { describe, expect, it, vi } from 'vitest'
import type { ArtistPage, Collection, Track } from './api'
import { artistRecent, collectionRecent, deepTarget, noteRecent, playTarget, trackRecent } from './recent'
import type { DeepDeps } from './recent'

const track = (id: string): Track => ({ id, title: 'T' + id, artists: [{ id: 'a', name: 'Daft Punk' }, { id: 'b', name: 'Romanthony' }], duration: 1, thumb: 'https://lh3.googleusercontent.com/x=w544-h544' })
const coll = (kind: 'album' | 'playlist', n: number): Collection => ({ kind, id: 'MPREb_1', title: 'Discovery', subtitle: '2001', thumb: 'https://lh3.googleusercontent.com/c', artists: [], tracks: Array.from({ length: n }, (_, i) => track('t' + i)) })
const link = (o: object) => JSON.stringify(o)

function deps(over: Partial<DeepDeps['api']> = {}) {
  const calls: string[] = []
  const d: DeepDeps = {
    api: {
      recent: vi.fn(() => Promise.resolve()),
      album: vi.fn(() => Promise.resolve(coll('album', 3))),
      playlist: vi.fn(() => Promise.resolve(coll('playlist', 2))),
      artist: vi.fn(() => Promise.resolve({ id: 'UC1', name: 'Daft Punk', thumb: 'u', radio: { videoId: 'v', playlistId: 'RDAO1' }, songs: [track('s1')], shelves: [] } as ArtistPage)),
      ...over,
    },
    player: { play: vi.fn((tracks: Track[], i: number) => { calls.push('play:' + tracks.length + ':' + i) }), startRadio: vi.fn(() => { calls.push('radio') }) },
  }
  return { d, calls }
}

describe('deepTarget', () => {
  it('reads play links with a kind', () => {
    expect(deepTarget(link({ a: 'play', id: 'MPREb_1', kind: 'album' }))).toEqual({ kind: 'album', id: 'MPREb_1' })
    expect(deepTarget(link({ a: 'play', id: 'IluRBvnYMoY', kind: 'track' }))).toEqual({ kind: 'track', id: 'IluRBvnYMoY' })
  })
  it('defaults to a playlist and rejects anything else', () => {
    expect(deepTarget(link({ a: 'play', id: 'PL1' }))).toEqual({ kind: 'playlist', id: 'PL1' })
    expect(deepTarget(link({ a: 'open', id: 'PL1' }))).toBeNull()
    expect(deepTarget(link({ a: 'play' }))).toBeNull()
    expect(deepTarget(link({ a: 'play', id: 'x', kind: 'radio' }))).toBeNull()
    expect(deepTarget('not json')).toBeNull()
    expect(deepTarget(null)).toBeNull()
  })
})

describe('playTarget', () => {
  it('plays an album or playlist from its first song and records it', async () => {
    const { d, calls } = deps()
    expect(await playTarget(d, { kind: 'album', id: 'MPREb_1' })).toBe(true)
    expect(await playTarget(d, { kind: 'playlist', id: 'PL1' })).toBe(true)
    expect(calls).toEqual(['play:3:0', 'play:2:0'])
    expect(d.api.recent).toHaveBeenCalledTimes(2)
    expect(d.api.recent).toHaveBeenCalledWith({ kind: 'album', id: 'MPREb_1', title: 'Discovery', subtitle: '2001', image: 'https://lh3.googleusercontent.com/c' })
  })
  it('says false for an empty collection and plays nothing', async () => {
    const { d, calls } = deps({ album: () => Promise.resolve(coll('album', 0)) })
    expect(await playTarget(d, { kind: 'album', id: 'MPREb_1' })).toBe(false)
    expect(calls).toEqual([])
  })
  it('starts a track as its radio and an artist like the Play button', async () => {
    const { d, calls } = deps()
    expect(await playTarget(d, { kind: 'track', id: 'IluRBvnYMoY' })).toBe(true)
    expect(d.player.startRadio).toHaveBeenCalledWith({ id: 'IluRBvnYMoY' })
    expect(await playTarget(d, { kind: 'artist', id: 'UC1' })).toBe(true)
    expect(d.player.play).toHaveBeenCalledWith([expect.objectContaining({ id: 's1' })], 0, { list: 'RDAO1' })
    expect(calls).toEqual(['radio', 'play:1:0'])
  })
  it('falls back to the artist radio when there are no songs, and rejects when the server is down', async () => {
    const { d } = deps({ artist: () => Promise.resolve({ id: 'UC1', name: 'X', thumb: '', radio: { videoId: 'v', playlistId: 'RD1' }, songs: [], shelves: [] }) })
    expect(await playTarget(d, { kind: 'artist', id: 'UC1' })).toBe(true)
    expect(d.player.startRadio).toHaveBeenCalledWith({ id: 'v', list: 'RD1' })
    const down = deps({ playlist: () => Promise.reject(new Error('Cannot reach')) })
    await expect(playTarget(down.d, { kind: 'playlist', id: 'PL1' })).rejects.toThrow('Cannot reach')
  })
})

describe('noteRecent', () => {
  it('builds bodies from tracks, collections and artists', () => {
    expect(trackRecent(track('abc'))).toEqual({ kind: 'track', id: 'abc', title: 'Tabc', subtitle: 'Daft Punk, Romanthony', image: 'https://lh3.googleusercontent.com/x=w544-h544' })
    expect(collectionRecent(coll('playlist', 1)).kind).toBe('playlist')
    expect(artistRecent({ id: 'UC1', name: 'Daft Punk', thumb: 'u', songs: [], shelves: [] })).toMatchObject({ kind: 'artist', title: 'Daft Punk' })
  })
  it('never throws, even when the call fails or throws', () => {
    expect(() => noteRecent({ recent: () => Promise.reject(new Error('x')) }, { kind: 'album', id: 'a', title: 't', subtitle: '', image: '' })).not.toThrow()
    expect(() => noteRecent({ recent: () => { throw new Error('x') } }, { kind: 'album', id: 'a', title: 't', subtitle: '', image: '' })).not.toThrow()
    const api = { recent: vi.fn(() => Promise.resolve()) }
    noteRecent(api, { kind: 'album', id: '', title: 't', subtitle: '', image: '' })
    expect(api.recent).not.toHaveBeenCalled()
  })
})
