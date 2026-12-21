import { describe, expect, it } from 'vitest'
import type { LibraryResult, Track } from './api'
import { LIKED_SHOWN, likedPreview, librarySections, uniqueTracks } from './library'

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

  it('shows the first liked songs of an artist, with Show all only when there are more', () => {
    const many = [1, 2, 3, 4, 5, 6, 7].map((n) => track('t' + n))
    expect(likedPreview(many, false)).toEqual({ shown: many.slice(0, LIKED_SHOWN), more: true })
    expect(likedPreview(many, true)).toEqual({ shown: many, more: false })
    expect(likedPreview(many.slice(0, 2), false)).toEqual({ shown: many.slice(0, 2), more: false })
  })

  it('lists saved albums when the server sends them', () => {
    const lib: LibraryResult = { playlists: [], liked: [], albums: [{ kind: 'album', id: 'MPREb_x', title: 'x', subtitle: '', thumb: '' }], artists: [], history: [] }
    expect(librarySections(lib)).toEqual(['albums'])
  })
})
