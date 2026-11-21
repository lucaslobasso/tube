import { artPx, isLow } from './low'
// Talks to the Station server. Types mirror server/Station.Server/Models.cs.

export interface Ref {
  id: string
  name: string
}

export interface Track {
  id: string
  title: string
  artists: Ref[]
  album?: Ref
  /** Seconds; 0 when unknown. */
  duration: number
  thumb: string
}

export type CardKind = 'song' | 'video' | 'album' | 'playlist' | 'artist'

export interface Card {
  kind: CardKind
  id: string
  title: string
  subtitle: string
  thumb: string
  track?: Track
}

export interface Shelf {
  title: string
  items: Card[]
}

export interface SearchResult {
  songs: Track[]
  albums: Card[]
  artists: Card[]
  playlists: Card[]
}

export interface Collection {
  kind: 'album' | 'playlist'
  id: string
  title: string
  subtitle: string
  thumb: string
  artists: Ref[]
  tracks: Track[]
}

export interface ArtistPage {
  id: string
  name: string
  thumb: string
  radio?: { videoId: string; playlistId: string }
  songs: Track[]
  shelves: Shelf[]
}

export interface RadioResult {
  tracks: Track[]
  continuation?: string
}

/** Turns what the user typed into a base URL: adds http:// and the default port, drops a trailing slash. */
export function normalizeServer(input: string): string {
  let s = input.trim()
  if (!s) return ''
  if (!/^https?:\/\//i.test(s)) s = 'http://' + s
  s = s.replace(/\/+$/, '')
  // Add the default port when none was given (host only, no path).
  const m = /^(https?:\/\/)([^/:]+)$/i.exec(s)
  if (m) s = m[1] + m[2] + ':7336'
  return s
}

/** googleusercontent images can be requested at any size. */
export function thumb(url: string, px: number): string {
  if (!url) return url
  if (url.indexOf('googleusercontent.com') < 0 && url.indexOf('ggpht.com') < 0) return url
  return url.replace(/=w\d+-h\d+[^/]*$/, '=w' + px + '-h' + px + '-l90-rj')
}

export class Api {
  constructor(public readonly base: string) {}

  private get<T>(path: string): Promise<T> {
    return fetch(this.base + '/api' + path).then((res) => {
      if (res.ok) return res.json() as Promise<T>
      return res.json().then(
        (body: { error?: string }) => { throw new Error(body && body.error ? body.error : 'Server error ' + res.status) },
        () => { throw new Error('Server error ' + res.status) },
      )
    }, () => {
      throw new Error('Cannot reach the Station server at ' + this.base)
    })
  }

  info() { return this.get<{ name: string; version: string; extractor: boolean }>('/info') }
  home() { return this.get<{ shelves: Shelf[] }>('/home') }
  search(q: string) { return this.get<SearchResult>('/search?q=' + encodeURIComponent(q)) }
  album(id: string) { return this.get<Collection>('/album/' + encodeURIComponent(id)) }
  playlist(id: string) { return this.get<Collection>('/playlist/' + encodeURIComponent(id)) }
  artist(id: string) { return this.get<ArtistPage>('/artist/' + encodeURIComponent(id)) }

  radio(seed: RadioSeed, continuation?: string): Promise<RadioResult> {
    const parts: string[] = []
    if (seed.id) parts.push('id=' + encodeURIComponent(seed.id))
    if (seed.list) parts.push('list=' + encodeURIComponent(seed.list))
    if (continuation) parts.push('cont=' + encodeURIComponent(continuation))
    return this.get<RadioResult>('/radio?' + parts.join('&'))
  }

  streamUrl(id: string): string {
    return this.base + '/api/stream/' + encodeURIComponent(id) + (isLow() ? '?q=low' : '')
  }

  /** Album art at `px`, through the server (cached there, and reliable on a TV). */
  img(url: string, px: number): string {
    return url ? this.base + '/api/img?u=' + encodeURIComponent(thumb(url, artPx(px))) : ''
  }

  /** Asks the server to resolve a track ahead of time; fire and forget. */
  prepare(id: string): void {
    fetch(this.base + '/api/prepare/' + encodeURIComponent(id) + (isLow() ? '?q=low' : '')).then(() => undefined, () => undefined)
  }
}

/** What an endless radio is started from: a track, a playlist (e.g. an artist mix) or both. */
export interface RadioSeed {
  id?: string
  list?: string
}
