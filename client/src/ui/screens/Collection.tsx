import { useState } from 'preact/hooks'
import { shuffled } from '../../queue'
import { useAccount } from '../../account'
import { showToast } from '../overlays'
import { collectionRecent, noteRecent } from '../../recent'
import type { Track } from '../../api'
import { useApp, ScreenFrame } from '../app'
import { Art, Button, EmptyState, Icon, Loader, TrackList, useAsync } from '../components'
import { usePlayerState } from '../PlayerBar'

/** An album or a playlist. */
export function CollectionScreen(props: { active: boolean; kind: 'album' | 'playlist'; id: string }) {
  const { api, player, nav } = useApp()
  const s = usePlayerState()
  const state = useAsync(() => (props.kind === 'album' ? api.album(props.id) : api.playlist(props.id)), [api, props.id])
  const current = s.index >= 0 ? s.tracks[s.index] : null

  return (
    <ScreenFrame active={props.active} onRefresh={state.reload}>
      <Loader state={state}>
        {(c) => {
          const play = (tracks: Track[], i: number) => {
            player.play(tracks, i)
            noteRecent(api, collectionRecent(c))
          }
          return (
          <>
            <header class="hero">
              <Art src={c.thumb} px={400} class="hero-art" />
              <div class="hero-text">
                <div class="hero-kind">{c.kind === 'album' ? 'Album' : 'Playlist'}</div>
                <h1 class="hero-title">{c.title}</h1>
                <div class="hero-sub">
                  {c.artists.map((a, i) => (
                    <span key={a.id + i}>
                      {i ? ', ' : ''}
                      {a.id
                        ? <a class="link" data-f="" tabIndex={-1} onClick={() => nav.push({ name: 'artist', id: a.id })}>{a.name}</a>
                        : a.name}
                    </span>
                  ))}
                </div>
                <div class="hero-sub hero-meta">{c.subtitle}</div>
                {c.tracks.length ? (
                  <div class="actions hero-actions">
                    <Button primary first onClick={() => play(c.tracks, 0)}><Icon name="play" />Play</Button>
                    <Button class="btn-secondary" onClick={() => play(shuffled(c.tracks), 0)}><Icon name="shuffle" />Shuffle</Button>
                    {c.kind === 'album' ? <SaveAlbum id={c.id} title={c.title} /> : null}
                  </div>
                ) : null}
              </div>
            </header>
            {c.tracks.length ? (
              <TrackList
                tracks={c.tracks}
                showArt={c.kind === 'playlist'}
                showAlbum={c.kind === 'playlist'}
                currentId={current ? current.id : undefined}
                onPlay={(i) => play(c.tracks, i)}
              />
            ) : (
              <EmptyState
                icon="music"
                title={c.kind === 'album' ? 'No playable songs' : 'This playlist is empty'}
                text={c.kind === 'album' ? 'YouTube Music lists no tracks for this album.' : 'There is nothing in it yet, or its songs are not available.'}
              >
                <Button first onClick={() => nav.back()}><Icon name="chevron-left" />Go back</Button>
              </EmptyState>
            )}
          </>
          )
        }}
      </Loader>
    </ScreenFrame>
  )
}

/**
 * Save to library / Saved (signed in, albums only). Shown only once the server could tell whether the album
 * is saved: when YouTube refuses the TV client that saved albums need, the button stays away.
 */
function SaveAlbum(props: { id: string; title: string }) {
  const { api } = useApp()
  const signedIn = useAccount().state === 'signedIn'
  const state = useAsync(() => (signedIn ? api.albumSaved(props.id).then((r) => r.saved) : Promise.reject(new Error('not signed in'))), [api, props.id, signedIn])
  const [local, setLocal] = useState<boolean | null>(null)
  const [busy, setBusy] = useState(false)
  if (!signedIn || state.data === undefined) return null
  const saved = local === null ? state.data : local
  const toggle = () => {
    if (busy) return
    const next = !saved
    setBusy(true)
    setLocal(next)
    api.saveAlbum(props.id, next).then(() => {
      setBusy(false)
      showToast(next ? 'Saved ' + props.title + ' to your library' : 'Removed ' + props.title + ' from your library')
    }, (e: Error) => {
      setBusy(false)
      setLocal(saved)
      showToast(e.message || 'Could not change your library', true)
    })
  }
  return (
    <Button class={'btn-secondary' + (saved ? ' is-saved' : '')} title={saved ? 'Remove from library' : 'Save to library'} onClick={toggle}>
      <Icon name={saved ? 'bookmark-filled' : 'bookmark'} />{saved ? 'Saved' : 'Save'}
    </Button>
  )
}
