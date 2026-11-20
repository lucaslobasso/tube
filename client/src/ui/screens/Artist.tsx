import { useApp, ScreenFrame } from '../app'
import { Art, Button, Icon, Loader, ShelfRow, TrackList, useAsync } from '../components'
import { usePlayerState } from '../PlayerBar'

export function ArtistScreen(props: { active: boolean; id: string }) {
  const { api, player } = useApp()
  const s = usePlayerState()
  const state = useAsync(() => api.artist(props.id), [api, props.id])
  const current = s.index >= 0 ? s.tracks[s.index] : null

  return (
    <ScreenFrame active={props.active}>
      <Loader state={state}>
        {(a) => (
          <>
            <header class="hero">
              <Art src={a.thumb} px={400} round class="hero-art" />
              <div class="hero-text">
                <div class="hero-kind">Artist</div>
                <h1 class="hero-title">{a.name}</h1>
                <div class="hero-actions">
                  {a.songs.length
                    ? <Button primary first onClick={() => player.play(a.songs, 0, a.radio ? { list: a.radio.playlistId } : undefined)}><Icon name="play" />Play</Button>
                    : null}
                  {a.radio
                    ? <Button first={!a.songs.length} onClick={() => player.startRadio({ id: a.radio!.videoId, list: a.radio!.playlistId })}><Icon name="radio" />Radio</Button>
                    : null}
                </div>
              </div>
            </header>
            {a.songs.length ? (
              <section class="section">
                <h2 class="shelf-title">Top songs</h2>
                <TrackList tracks={a.songs} showArt showAlbum currentId={current ? current.id : undefined} onPlay={(i) => player.play(a.songs, i)} />
              </section>
            ) : null}
            {a.shelves.map((sh, i) => <ShelfRow key={sh.title + i} title={sh.title} items={sh.items} />)}
          </>
        )}
      </Loader>
    </ScreenFrame>
  )
}
