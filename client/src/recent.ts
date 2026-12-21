// "Recently played" for the TV's Smart Hub tiles: the client tells the server when playback of a track
// or collection starts (POST /api/recent), and starts one again when a Smart Hub tile is clicked
// (transit-ui onDeepLink, action_data {"a":"play","id":...,"kind":...}; see server Preview.cs).
// Tizen 5.0 (Chromium 63) safe: no modern built-ins.

import type { ArtistPage, Collection, Track } from './api'
import { parseDeepLink } from './ui/transit/src/shell/shell'

export type RecentKind = 'track' | 'album' | 'playlist' | 'artist'

export interface RecentBody {
  kind: RecentKind
  id: string
  title: string
  subtitle: string
  /** The artwork's own Google URL (not the local /api/img one). */
  image: string
}

/** The slice of Api that recording needs. */
export interface RecentApi {
  recent(body: RecentBody): Promise<unknown>
}

/** Fire and forget: a failure only means a tile is missing later. */
export function noteRecent(api: RecentApi, body: RecentBody): void {
  if (!body.id || !body.title) return
  try {
    api.recent(body).then(undefined, () => undefined)
  } catch (e) {
    /* never break playback */
  }
}

export function trackRecent(t: Track): RecentBody {
  return { kind: 'track', id: t.id, title: t.title, subtitle: t.artists.map((a) => a.name).join(', '), image: t.thumb }
}

export function collectionRecent(c: Collection): RecentBody {
  return { kind: c.kind, id: c.id, title: c.title, subtitle: c.subtitle, image: c.thumb }
}

export function artistRecent(a: ArtistPage): RecentBody {
  return { kind: 'artist', id: a.id, title: a.name, subtitle: 'Artist', image: a.thumb }
}

export interface DeepTarget {
  kind: RecentKind
  id: string
}

/** What a Smart Hub tile asks for, or null for anything else. A missing kind means a playlist. */
export function deepTarget(data: string | null | undefined): DeepTarget | null {
  const link = parseDeepLink(data)
  if (!link || link.a !== 'play' || !link.id) return null
  const kind = link.kind === undefined ? 'playlist' : link.kind
  if (kind !== 'track' && kind !== 'album' && kind !== 'playlist' && kind !== 'artist') return null
  return { kind, id: link.id }
}

export interface DeepDeps {
  api: RecentApi & {
    album(id: string): Promise<Collection>
    playlist(id: string): Promise<Collection>
    artist(id: string): Promise<ArtistPage>
  }
  player: {
    play(tracks: Track[], start: number, radio?: { id?: string; list?: string }): void
    startRadio(seed: { id?: string; list?: string }): void
  }
}

/**
 * Starts what a tile points at: an album or playlist from its first song, an artist like its Play / Radio
 * buttons, a track as its radio (the song, then more like it). False when there was nothing to play.
 * Rejects when the server cannot be reached.
 */
export function playTarget(d: DeepDeps, t: DeepTarget): Promise<boolean> {
  if (t.kind === 'track') {
    d.player.startRadio({ id: t.id })
    return Promise.resolve(true)
  }
  if (t.kind === 'artist') {
    return d.api.artist(t.id).then((a) => {
      if (a.songs.length) d.player.play(a.songs, 0, a.radio ? { list: a.radio.playlistId } : undefined)
      else if (a.radio) d.player.startRadio({ id: a.radio.videoId, list: a.radio.playlistId })
      else return false
      noteRecent(d.api, artistRecent(a))
      return true
    })
  }
  return (t.kind === 'album' ? d.api.album(t.id) : d.api.playlist(t.id)).then((c) => {
    if (!c.tracks.length) return false
    d.player.play(c.tracks, 0)
    noteRecent(d.api, collectionRecent(c))
    return true
  })
}
