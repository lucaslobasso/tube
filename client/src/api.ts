import { artPx, isLow } from './low'
import { rlog } from './ui/transit/src/shell/remote-log'
import { deviceKey } from './ui/transit/src/shell/shell'
import { authCredentials, authHeaders, notifyUnauthorized, withMediaToken } from './ui/transit/src/auth/auth'
// Talks to the Tube server. Types mirror server/Tube.Server/Models.cs.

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
  /** 'albums' | 'singles' | 'similar' on an artist page (albums = the full album list); 'recent' | 'playlists' | 'albums' | 'artists' on the signed-in home. */
  kind?: string
  /** A collection id that opens the whole shelf (e.g. 'LM' for liked songs). */
  open?: string
}

/** GET /api/track/{id}: what Now playing needs to know about the song. */
export interface TrackInfo {
  album?: Ref
  artist?: Ref
  lyrics: boolean
}

/** GET /api/lyrics/{id} (404 when the song has none). */
export interface Lyrics {
  text: string
  source?: string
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
  /** Albums: the OLAK... audio playlist YouTube Music saves to the library. */
  audioPlaylistId?: string
}

/** GET /api/marks: which of the asked songs are liked, and which are in one of the account's playlists. */
export interface Marks {
  liked: string[]
  inPlaylist: string[]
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

/** "anonymous", "pending" (Google sign-in started, waiting for the user), "signedIn", or "expired" (Google refused the server's sign-in). */
export type AccountState = 'anonymous' | 'pending' | 'signedIn' | 'expired'

export interface Info {
  name: string
  version: string
  extractor: boolean
  /** Missing on servers older than the account feature. */
  account?: AccountState
  accountName?: string
  /** True when Google sign-in is configured on the server; missing = false. */
  accountLogin?: boolean
}

export interface LibraryResult {
  playlists: Card[]
  liked: Track[]
  albums: Card[]
  artists: Card[]
  history: Track[]
}

export type Rating = 'like' | 'dislike' | 'none'

export interface PlaylistOption {
  id: string
  title: string
  thumb: string
  /** The song is already in it. */
  contains: boolean
}

/** The server's /api/info name. "station" and "tunebox" are the app's former names (deprecated). */
export function isTubeServer(name: string): boolean {
  return name === 'tube' || name === 'station' || name === 'tunebox'
}

// ---- PIN gate (transit-ui 0.5.0) ---------------------------------------------------------
// The installed TV app sends its device key as a header (credentials omitted: file:// origin); the Windows
// app's host adds the header itself; browsers use the session cookie. <audio> and <img> cannot send headers,
// so on the TV (device key present) media URLs carry a short-lived ?tt= token kept fresh by Main.
let mediaToken: string | null = null
export function setMediaToken(token: string | null): void {
  mediaToken = token
}
const media = (url: string): string => withMediaToken(url, deviceKey() ? mediaToken : null)

/** Called when a server answer says the account's sign-in expired (X-Tube-Account: expired). */
let onExpired: () => void = () => undefined
export function setExpiredHandler(fn: () => void): void {
  onExpired = fn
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

// ---- server reachability (the nav's status dot) ------------------------------------------
// Every API answer says the server is up; a request that never got an answer says it is down.
// null until the first request finishes.
let reachable: boolean | null = null
const reachListeners: Array<(r: boolean) => void> = []

export function serverReachable(): boolean | null {
  return reachable
}

export function onReachableChange(fn: (r: boolean) => void): () => void {
  reachListeners.push(fn)
  return () => {
    const i = reachListeners.indexOf(fn)
    if (i >= 0) reachListeners.splice(i, 1)
  }
}

function setReachable(r: boolean): void {
  if (reachable === r) return
  reachable = r
  for (const fn of reachListeners.slice()) fn(r)
}

/** GET /api/account and the login / logout answers. expiresAt is unix seconds. */
export interface AccountStatus {
  state: AccountState
  name: string
  userCode?: string
  verificationUrl?: string
  expiresAt?: number
  error?: string
  loginAvailable: boolean
}

/** Adds the device key header and the credentials mode the gate needs to a fetch. */
function withAuth(init: RequestInit | undefined): RequestInit {
  const key = deviceKey()
  const headers: { [name: string]: string } = {}
  const given = init && init.headers ? (init.headers as { [name: string]: string }) : {}
  for (const k in given) headers[k] = given[k]
  const extra = authHeaders(key)
  for (const k in extra) headers[k] = extra[k]
  return { ...(init || {}), headers, credentials: authCredentials(key) }
}

export class Api {
  constructor(public readonly base: string) {}

  private get<T>(path: string): Promise<T> {
    return this.send<T>(path, undefined)
  }

  /** POSTs JSON (the server refuses anything else for account changes). */
  private post<T>(path: string, body: object): Promise<T> {
    return this.send<T>(path, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) })
  }

  private send<T>(path: string, init: RequestInit | undefined): Promise<T> {
    return fetch(this.base + '/api' + path, withAuth(init)).then((res) => {
      setReachable(true)
      if (res.headers.get('X-Tube-Account') === 'expired') onExpired()
      if (res.status === 204) return undefined as unknown as T
      if (res.ok) return res.json() as Promise<T>
      rlog('api', res.status + ' ' + path.split('?')[0], 'warn')
      const fail = (msg: string): never => { throw Object.assign(new Error(msg), { status: res.status }) }
      return res.json().then(
        (body: { error?: string }) => {
          // The PIN gate's 401 ("Sign in to Tube"); Tube's own 401 is the Google account, not the gate.
          if (res.status === 401 && body && typeof body.error === 'string' && body.error.indexOf('Sign in to ') === 0) notifyUnauthorized()
          return fail(body && body.error ? body.error : 'Server error ' + res.status)
        },
        () => fail('Server error ' + res.status),
      )
    }, () => {
      setReachable(false)
      rlog('api', 'cannot reach the server: ' + path.split('?')[0], 'error')
      throw new Error('Cannot reach the Tube server at ' + this.base)
    })
  }

  info() { return this.get<Info>('/info') }
  home() { return this.get<{ shelves: Shelf[] }>('/home') }
  search(q: string) { return this.get<SearchResult>('/search?q=' + encodeURIComponent(q)) }
  album(id: string) { return this.get<Collection>('/album/' + encodeURIComponent(id)) }
  playlist(id: string) { return this.get<Collection>('/playlist/' + encodeURIComponent(id)) }
  artist(id: string) { return this.get<ArtistPage>('/artist/' + encodeURIComponent(id)) }
  trackInfo(id: string) { return this.get<TrackInfo>('/track/' + encodeURIComponent(id)) }
  /** The lyrics, or null when the song has none (404). */
  lyrics(id: string): Promise<Lyrics | null> {
    return this.get<Lyrics>('/lyrics/' + encodeURIComponent(id)).catch((e: Error & { status?: number }) => {
      if (e && e.status === 404) return null
      throw e
    })
  }

  // ---- account (401 when the server is not signed in) ----
  accountStatus() { return this.get<AccountStatus>('/account') }
  /** Starts the Google device flow: state 'pending' with userCode + verificationUrl. */
  login() { return this.post<AccountStatus>('/account/login', {}) }
  logout() { return this.post<AccountStatus>('/account/logout', {}) }
  library() { return this.get<LibraryResult>('/library') }
  likeStatus(id: string) { return this.get<{ rating: Rating }>('/like/' + encodeURIComponent(id)) }
  rate(id: string, rating: Rating) { return this.post<{ rating: Rating }>('/like/' + encodeURIComponent(id), { rating }) }
  /** The playlists the account can add `videoId` to. */
  myPlaylists(videoId: string) { return this.get<{ playlists: PlaylistOption[] }>('/my-playlists?id=' + encodeURIComponent(videoId)) }
  addToPlaylist(playlistId: string, videoId: string) { return this.post<void>('/playlist/' + encodeURIComponent(playlistId) + '/add', { videoId }) }
  /** Tells the server playback of a track or collection started (the TV's Smart Hub tiles); see recent.ts. */
  recent(body: { kind: string; id: string; title: string; subtitle: string; image: string }) { return this.post<void>('/recent', body) }
  createPlaylist(title: string, videoId?: string) { return this.post<{ id: string }>('/playlists', { title, videoId }) }
  /** Liked / in-a-playlist marks for up to 200 songs (empty when not signed in). */
  marks(ids: string[]) { return this.get<Marks>('/marks?ids=' + ids.map(encodeURIComponent).join(',')) }
  /** The account's liked songs by an artist (empty when not signed in). */
  artistLiked(id: string) { return this.get<{ tracks: Track[] }>('/artist/' + encodeURIComponent(id) + '/liked') }
  /** Whether an album is saved to the YouTube Music library (fails when YouTube refuses the TV client). */
  albumSaved(id: string) { return this.get<{ saved: boolean }>('/album/' + encodeURIComponent(id) + '/saved') }
  saveAlbum(id: string, saved: boolean) { return this.post<{ saved: boolean }>('/album/' + encodeURIComponent(id) + '/save', { saved }) }

  radio(seed: RadioSeed, continuation?: string): Promise<RadioResult> {
    const parts: string[] = []
    if (seed.id) parts.push('id=' + encodeURIComponent(seed.id))
    if (seed.list) parts.push('list=' + encodeURIComponent(seed.list))
    if (continuation) parts.push('cont=' + encodeURIComponent(continuation))
    return this.get<RadioResult>('/radio?' + parts.join('&'))
  }

  streamUrl(id: string): string {
    return media(this.base + '/api/stream/' + encodeURIComponent(id) + (isLow() ? '?q=low' : ''))
  }

  /** Album art at `px`, through the server (cached there, and reliable on a TV). */
  img(url: string, px: number): string {
    return url ? media(this.base + '/api/img?u=' + encodeURIComponent(thumb(url, artPx(px)))) : ''
  }

  /** Asks the server to resolve a track ahead of time; fire and forget. */
  prepare(id: string): void {
    fetch(this.base + '/api/prepare/' + encodeURIComponent(id) + (isLow() ? '?q=low' : ''), withAuth(undefined)).then(
      (res) => { if (!res.ok) rlog('api', 'prepare ' + id + ' failed: ' + res.status, 'warn') },
      () => rlog('api', 'prepare ' + id + ': server not reachable', 'warn'),
    )
  }
}

/** What an endless radio is started from: a track, a playlist (e.g. an artist mix) or both. */
export interface RadioSeed {
  id?: string
  list?: string
}
