import { useEffect, useRef, useState } from 'preact/hooks'
import type { SearchResult } from '../../api'
import { isTizen } from '../../platform'
import { useApp, ScreenFrame } from '../app'
import { EmptyState, ErrorState, ShelfRow, Spinner, TextField, TrackList } from '../components'
import { usePlayerState } from '../PlayerBar'

const SONGS_SHOWN = 8

export function Search(props: { active: boolean }) {
  const { api, player } = useApp()
  const s = usePlayerState()
  const [text, setText] = useState('')
  const [result, setResult] = useState<SearchResult | null>(null)
  const [query, setQuery] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const gen = useRef(0)
  const timer = useRef(0)

  const run = (q: string): Promise<void> => {
    q = q.trim()
    if (!q) return Promise.resolve()
    const g = ++gen.current
    setBusy(true)
    setError('')
    return api.search(q).then((r) => {
      if (g !== gen.current) return
      setResult(r)
      setQuery(q)
      setBusy(false)
    }, (e: Error) => {
      if (g !== gen.current) return
      setError(e.message)
      setBusy(false)
    })
  }

  // On a computer, search as you type. On a TV the on-screen keyboard makes that noisy: search on Done.
  const onInput = (v: string) => {
    setText(v)
    if (isTizen) return
    clearTimeout(timer.current)
    timer.current = window.setTimeout(() => run(v), 400)
  }
  useEffect(() => () => clearTimeout(timer.current), [])

  const current = s.index >= 0 ? s.tracks[s.index] : null
  const songs = result ? result.songs.slice(0, SONGS_SHOWN) : []
  const nothing = result && !songs.length && !result.artists.length && !result.albums.length && !result.playlists.length

  return (
    <ScreenFrame active={props.active} onRefresh={() => run(query)}>
      <h1 class="page-title">Search</h1>
      <div class="search-head">
        <TextField value={text} onInput={onInput} onSubmit={() => run(text)} placeholder="Songs, albums, artists" label="Search YouTube Music" first autoFocus />
      </div>
      {busy && !result ? <Spinner /> : null}
      {error ? <ErrorState title="Search failed" text={error} onRetry={() => run(text)} /> : null}
      {!result && !busy && !error ? (
        <EmptyState
          icon="search"
          title="Find something to play"
          text={isTizen
            ? 'Press OK on the field above to type, then Done to search songs, albums, artists and playlists.'
            : 'Type above to search songs, albums, artists and playlists on YouTube Music.'}
          class="empty-start"
        />
      ) : null}
      {result ? (
        <div class={busy ? 'stale' : ''}>
          {songs.length ? (
            <section class="section">
              <h2 class="section-title">Songs</h2>
              {/* Playing a search result starts its radio, like YouTube Music does. */}
              <TrackList tracks={songs} showArt showAlbum currentId={current ? current.id : undefined} onPlay={(i) => player.playSong(songs[i])} />
            </section>
          ) : null}
          {result.artists.length ? <ShelfRow title="Artists" items={result.artists} /> : null}
          {result.albums.length ? <ShelfRow title="Albums" items={result.albums} /> : null}
          {result.playlists.length ? <ShelfRow title="Playlists" items={result.playlists} /> : null}
          {nothing
            ? <EmptyState icon="search" title="No results" text={'Nothing matched “' + query + '”. Check the spelling or try fewer words.'} />
            : null}
        </div>
      ) : null}
    </ScreenFrame>
  )
}
