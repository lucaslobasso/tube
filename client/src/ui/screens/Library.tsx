import { shuffled } from '../../queue'
import { LIKED_PLAYLIST, ROWS_SHOWN, librarySections, uniqueTracks } from '../../library'
import { useAccount } from '../../account'
import { noteRecent } from '../../recent'
import { useApp, ScreenFrame } from '../app'
import { Button, EmptyState, Icon, Loader, ShelfRow, ShelfSkeleton, TrackList, useAsync } from '../components'
import { usePlayerState } from '../PlayerBar'

/** The signed-in account's library: liked songs, playlists, saved albums, artists (the server sends no history). */
export function LibraryScreen(props: { active: boolean }) {
  const { api, player, nav } = useApp()
  const s = usePlayerState()
  const acct = useAccount()
  const state = useAsync(() => api.library(), [api, acct.state === 'signedIn'])
  const current = s.index >= 0 ? s.tracks[s.index] : null
  const currentId = current ? current.id : undefined

  return (
    <ScreenFrame active={props.active} onRefresh={state.reload}>
      <h1 class="page-title">Library</h1>
      <Loader state={state} skeleton={<ShelfSkeleton rows={3} />}>
        {(lib) => {
          const sections = librarySections(lib)
          if (!sections.length) {
            return (
              <EmptyState icon="library" title="Your library is empty" text="Like songs and save playlists, albums and artists on YouTube Music, and they show up here.">
                <Button first onClick={() => nav.tab({ name: 'home' })}><Icon name="home" />Home</Button>
              </EmptyState>
            )
          }
          const playLiked = (n: number, shuffle: boolean) => {
            player.play(shuffle ? shuffled(lib.liked) : lib.liked, n)
            noteRecent(api, { kind: 'playlist', id: LIKED_PLAYLIST, title: 'Liked music', subtitle: lib.liked.length + ' songs', image: lib.liked[0] ? lib.liked[0].thumb : '' })
          }
          const history = uniqueTracks(lib.history).slice(0, ROWS_SHOWN)
          return (
            <>
              {sections.map((sec, i) => {
                const first = i === 0
                if (sec === 'liked') {
                  const shown = lib.liked.slice(0, ROWS_SHOWN)
                  return (
                    <section class="section" key={sec}>
                      <h2 class="section-title">Liked songs</h2>
                      <div class="actions section-actions">
                        <Button primary first={first} onClick={() => playLiked(0, false)}><Icon name="play" />Play</Button>
                        <Button class="btn-secondary" onClick={() => playLiked(0, true)}><Icon name="shuffle" />Shuffle</Button>
                        <Button onClick={() => nav.push({ name: 'playlist', id: LIKED_PLAYLIST })}><Icon name="list-view" />All liked songs</Button>
                      </div>
                      <TrackList tracks={shown} showArt showAlbum currentId={currentId} onPlay={(n) => playLiked(n, false)} />
                    </section>
                  )
                }
                if (sec === 'history') {
                  return (
                    <section class="section" key={sec}>
                      <h2 class="section-title">Recently played</h2>
                      <TrackList tracks={history} showArt showAlbum currentId={currentId} firstFocus={first} onPlay={(n) => player.playSong(history[n])} />
                    </section>
                  )
                }
                const items = sec === 'playlists' ? lib.playlists : sec === 'albums' ? lib.albums : lib.artists
                const title = sec === 'playlists' ? 'Playlists' : sec === 'albums' ? 'Albums' : 'Artists'
                return <ShelfRow key={sec} title={title} items={items} first={first} />
              })}
            </>
          )
        }}
      </Loader>
    </ScreenFrame>
  )
}
