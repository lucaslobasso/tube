import { useEffect, useRef, useState } from 'preact/hooks'
import type { SearchResult } from '../../api'
import { isTizen } from '../../platform'
import { useApp, ScreenFrame } from '../app'
import { Message, ShelfRow, Spinner, TextField, TrackList } from '../components'
import { usePlayerState } from '../PlayerBar'

const SONGS_SHOWN = 8

export function Search(props: { active: boolean }) {
  const { api, player } = useApp()
  const s = usePlayerState()
  const [text, setText] = useState('')
  const [result, setResult] = useState<SearchResult | null>(null)
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const gen = useRef(0)
  const timer = useRef(0)

  const run = (q: string) => {
    q = q.trim()
    if (!q) return
    const g = ++gen.current
    setBusy(true)
    setError('')
    api.search(q).then((r) => {
      if (g !== gen.current) return
      setResult(r)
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

  return (
    <ScreenFrame active={props.active}>
      <div class="search-head">
        <TextField value={text} onInput={onInput} onSubmit={() => run(text)} placeholder="Songs, albums, artists" first autoFocus />
      </div>
      {busy && !result ? <Spinner /> : null}
      {error ? <Message text={error} onRetry={() => run(text)} /> : null}
      {result ? (
        <div class={busy ? 'stale' : ''}>
          {songs.length ? (
            <section class="section">
              <h2 class="shelf-title">Songs</h2>
              {/* Playing a search result starts its radio, like YouTube Music does. */}
              <TrackList tracks={songs} showArt showAlbum currentId={current ? current.id : undefined} onPlay={(i) => player.playSong(songs[i])} />
            </section>
          ) : null}
          {result.artists.length ? <ShelfRow title="Artists" items={result.artists} /> : null}
          {result.albums.length ? <ShelfRow title="Albums" items={result.albums} /> : null}
          {result.playlists.length ? <ShelfRow title="Playlists" items={result.playlists} /> : null}
          {!songs.length && !result.artists.length && !result.albums.length && !result.playlists.length
            ? <p class="hint">No results.</p> : null}
        </div>
      ) : null}
    </ScreenFrame>
  )
}
