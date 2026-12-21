// Pure helpers for the Library screen (signed in).

import type { LibraryResult, Track } from './api'

export type LibrarySection = 'liked' | 'playlists' | 'albums' | 'artists' | 'history'

/** Liked songs and history show this many rows; the full liked list opens as a playlist. */
export const ROWS_SHOWN = 10

/** The sections to show, in order, skipping empty ones. */
export function librarySections(lib: LibraryResult): LibrarySection[] {
  const out: LibrarySection[] = []
  if (lib.liked && lib.liked.length) out.push('liked')
  if (lib.playlists && lib.playlists.length) out.push('playlists')
  if (lib.albums && lib.albums.length) out.push('albums')
  if (lib.artists && lib.artists.length) out.push('artists')
  if (lib.history && lib.history.length) out.push('history')
  return out
}

/** History lists the same song once per play: keep the first (latest) of each. */
export function uniqueTracks(tracks: Track[]): Track[] {
  const seen: { [id: string]: boolean } = {}
  const out: Track[] = []
  for (const t of tracks) {
    if (seen[t.id]) continue
    seen[t.id] = true
    out.push(t)
  }
  return out
}

/** An artist page shows this many of your liked songs by the artist before "Show all". */
export const LIKED_SHOWN = 5

/** The liked songs to show on an artist page, and whether a "Show all" is needed. */
export function likedPreview(tracks: Track[], all: boolean): { shown: Track[]; more: boolean } {
  if (all || tracks.length <= LIKED_SHOWN) return { shown: tracks, more: false }
  return { shown: tracks.slice(0, LIKED_SHOWN), more: true }
}

/** The id of the liked songs playlist (the full list, opened as a playlist page). */
export const LIKED_PLAYLIST = 'LM'
