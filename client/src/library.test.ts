import { describe, expect, it } from 'vitest'
import type { LibraryResult, Track } from './api'
import { librarySections, uniqueTracks } from './library'

const track = (id: string): Track => ({ id, title: id, artists: [], duration: 0, thumb: '' })
const card = (id: string) => ({ kind: 'playlist' as const, id, title: id, subtitle: '', thumb: '' })

describe('library', () => {
  it('lists non-empty sections in order', () => {
    const lib: LibraryResult = { playlists: [card('VLx')], liked: [track('a')], albums: [], artists: [], history: [track('b')] }
    expect(librarySections(lib)).toEqual(['liked', 'playlists', 'history'])
    expect(librarySections({ playlists: [], liked: [], albums: [], artists: [], history: [] })).toEqual([])
  })

  it('keeps the latest play of each song in history', () => {
    expect(uniqueTracks([track('a'), track('b'), track('a'), track('c')]).map((t) => t.id)).toEqual(['a', 'b', 'c'])
  })
})
