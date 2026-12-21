import { useRef, useState } from 'preact/hooks'
import type { ArtistPage, Track } from '../../api'
import { useAccount } from '../../account'
import { LIKED_SHOWN, likedPreview } from '../../library'
import { focusEl, keysMode } from '../focus'
import { artistRecent, noteRecent } from '../../recent'
import { useApp, ScreenFrame } from '../app'
import { Art, Button, EmptyState, Icon, Loader, TabButton, Tabs, Tile, TrackList, useAsync } from '../components'
import { ARTIST_TAB_LABELS, artistTabs, type ArtistTabId } from '../artistTabs'
import { usePlayerState } from '../PlayerBar'

export function ArtistScreen(props: { active: boolean; id: string }) {
  const { api, player, nav } = useApp()
  const s = usePlayerState()
  const state = useAsync(() => api.artist(props.id), [api, props.id])
  const current = s.index >= 0 ? s.tracks[s.index] : null

  return (
    <ScreenFrame active={props.active} onRefresh={state.reload}>
      <Loader state={state}>
        {(a) => (
          <>
            <header class="hero hero-artist">
              <Art src={a.thumb} px={400} round class="hero-art" />
              <div class="hero-text">
                <div class="hero-kind">Artist</div>
                <h1 class="hero-title">{a.name}</h1>
                {a.songs.length || a.radio ? (
                  <div class="actions hero-actions">
                    {a.songs.length
                      ? <Button primary first onClick={() => { player.play(a.songs, 0, a.radio ? { list: a.radio.playlistId } : undefined); noteRecent(api, artistRecent(a)) }}><Icon name="play" />Play</Button>
                      : null}
                    {a.radio
                      ? <Button primary={!a.songs.length} first={!a.songs.length} onClick={() => { player.startRadio({ id: a.radio!.videoId, list: a.radio!.playlistId }); noteRecent(api, artistRecent(a)) }}><Icon name="radio" />Radio</Button>
                      : null}
                  </div>
                ) : null}
              </div>
            </header>
            <ArtistLiked id={a.id} currentId={current ? current.id : undefined} first={!a.songs.length && !a.radio} />
            <ArtistTabs a={a} currentId={current ? current.id : undefined} />
            {!a.songs.length && !artistTabs(a.shelves, 0).length ? (
              <EmptyState icon="user" title="Nothing here yet" text="YouTube Music has no songs or albums listed for this artist.">
                <Button first={!a.radio} onClick={() => nav.back()}><Icon name="chevron-left" />Go back</Button>
              </EmptyState>
            ) : null}
          </>
        )}
      </Loader>
    </ScreenFrame>
  )
}

/**
 * Your liked songs by this artist (signed in): the first few, and Show all. Hidden when there are none,
 * when not signed in, or when the list cannot be read.
 */
function ArtistLiked(props: { id: string; currentId?: string; first?: boolean }) {
  const { api, player } = useApp()
  const signedIn = useAccount().state === 'signedIn'
  const state = useAsync<Track[]>(() => (signedIn ? api.artistLiked(props.id).then((r) => r.tracks) : Promise.resolve([])), [api, props.id, signedIn])
  const [all, setAll] = useState(false)
  const box = useRef<HTMLElement>(null)
  const tracks = state.data || []
  // Show all removes its own button: the remote continues on the first newly shown song.
  const showAll = () => {
    setAll(true)
    requestAnimationFrame(() => {
      const rows = box.current ? box.current.querySelectorAll('.track') : null
      if (keysMode() && rows && rows.length > LIKED_SHOWN) focusEl(rows[LIKED_SHOWN] as HTMLElement)
    })
  }
  if (!tracks.length) return null
  const { shown, more } = likedPreview(tracks, all)
  return (
    <section class="section" ref={box}>
      <h2 class="section-title">Your liked songs</h2>
      <TrackList tracks={shown} showArt showAlbum currentId={props.currentId} firstFocus={props.first} onPlay={(i) => player.play(tracks, i)} />
      {more ? (
        <div class="actions section-more">
          <Button onClick={showAll}><Icon name="chevron-down" />{'Show all ' + tracks.length}</Button>
        </div>
      ) : null}
    </section>
  )
}

/** Albums / Singles & EPs / Top songs / Similar: only the tabs with content, the first one open. */
function ArtistTabs(props: { a: ArtistPage; currentId?: string }) {
  const { player } = useApp()
  const { a } = props
  const tabs = artistTabs(a.shelves, a.songs.length)
  const [pick, setPick] = useState<ArtistTabId | ''>('')
  if (!tabs.length) return null
  const shown = tabs.filter((t) => t.id === pick)[0] || tabs[0]
  return (
    <section class="section">
      <Tabs>
        {tabs.map((t, i) => (
          <TabButton key={t.id} label={ARTIST_TAB_LABELS[t.id]} on={t.id === shown.id} first={i === 0 && !a.songs.length && !a.radio} onClick={() => setPick(t.id)} />
        ))}
      </Tabs>
      {shown.id === 'songs'
        ? <TrackList tracks={a.songs} showArt showAlbum currentId={props.currentId} onPlay={(i) => player.play(a.songs, i)} />
        : <div class="shelf-grid">{(shown.items || []).map((c, i) => <Tile key={c.kind + c.id + i} card={c} />)}</div>}
    </section>
  )
}
