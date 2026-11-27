import { useState } from 'preact/hooks'
import type { Collection } from '../../api'
import { artistNames } from '../../player'
import { useApp, ScreenFrame } from '../app'
import { Art, Button, EmptyState, ErrorText, Icon, Loader, TrackList, useAsync } from '../components'
import { Ctl, PlayButton, SeekBar, usePlayerState } from '../PlayerBar'
import { useAccount, useRating } from '../../account'
import { DISLIKE_ICON, LIKE_ICON, LIKED_ICON, openPlaylistPicker, openTrackMenu, useRate } from '../overlays'

type Tab = 'next' | 'album'

export function NowPlaying(props: { active: boolean }) {
  const { api, player, nav } = useApp()
  const s = usePlayerState()
  const t = s.index >= 0 ? s.tracks[s.index] : null
  const [tab, setTab] = useState<Tab>('next')
  const signedIn = useAccount().state === 'signedIn'
  const rating = useRating(signedIn && t ? t.id : undefined, (id) => api.likeStatus(id).then((r) => r.rating))
  const doRate = useRate()

  if (!t) {
    return (
      <ScreenFrame active={props.active}>
        <h1 class="page-title">Playing</h1>
        <EmptyState icon="music" title="Nothing playing yet" text="Pick a song, an album or an artist's radio. Tube keeps the music going with a radio when the queue ends.">
          <Button first onClick={() => nav.tab({ name: 'home' })}><Icon name="home" />Home</Button>
          <Button onClick={() => nav.tab({ name: 'search' })}><Icon name="search" />Search</Button>
        </EmptyState>
      </ScreenFrame>
    )
  }

  const artist = t.artists.length && t.artists[0].id ? t.artists[0] : null
  const albumId = t.album && t.album.id ? t.album.id : ''
  const shown: Tab = tab === 'album' && albumId ? 'album' : 'next'
  const repeatTitle = s.repeat === 'one' ? 'Repeat: this song' : s.repeat === 'off' ? 'Repeat: off' : 'Repeat: all'

  return (
    <ScreenFrame active={props.active} class="now" fixed>
      {/* The song's art, blown up and blurred behind the screen: colour for the glass queue panel. */}
      <div class="art-backdrop" aria-hidden="true"><Art src={t.thumb} px={120} class="art-backdrop-img" /></div>
      <div class="now-main">
        <Art src={t.thumb} px={720} class="now-art" />
        <div class="now-info">
          <h1 class="now-title">{t.title}</h1>
          <div class="now-sub">
            {artist
              ? <a class="link" data-f="" tabIndex={-1} onClick={() => nav.push({ name: 'artist', id: artist.id })}>{artistNames(t)}</a>
              : artistNames(t)}
            {albumId
              ? <> · <a class="link" data-f="" tabIndex={-1} onClick={() => nav.push({ name: 'album', id: albumId })}>{t.album!.name}</a></>
              : null}
          </div>
          {s.error ? <div class="now-error"><ErrorText text={s.error} /></div> : null}
          <SeekBar active={props.active} />
          <div class="now-ctl">
            <Ctl icon="shuffle" title="Shuffle what's next" onClick={() => player.shuffle()} />
            <Ctl icon="skip-previous" title="Previous" onClick={() => player.prev()} />
            <PlayButton s={s} large first />
            <Ctl icon="skip-next" title="Next" onClick={() => player.next()} />
            <Ctl icon={s.repeat === 'one' ? 'repeat-one' : 'repeat'} title={repeatTitle} on={s.repeat !== 'off'} onClick={() => player.cycleRepeat()} />
          </div>
          {signedIn ? (
            <div class="now-ctl now-actions">
              <Ctl icon={rating === 'like' ? LIKED_ICON : LIKE_ICON} title={rating === 'like' ? 'Liked (press to undo)' : 'Like'} on={rating === 'like'} onClick={() => doRate(t.id, 'like')} />
              <Ctl icon={DISLIKE_ICON} title={rating === 'dislike' ? 'Disliked (press to undo)' : 'Dislike'} on={rating === 'dislike'} onClick={() => doRate(t.id, 'dislike')} />
              <Ctl icon="playlist-add" title="Add to playlist" onClick={() => openPlaylistPicker(t)} />
              <Ctl icon="more-vertical" title="More" onClick={() => openTrackMenu(t)} />
            </div>
          ) : null}
        </div>
      </div>
      <section class="now-queue glass">
        <div class="tabs" role="tablist">
          <TabButton label="Up next" on={shown === 'next'} onClick={() => setTab('next')} />
          {albumId ? <TabButton label="Album" on={shown === 'album'} onClick={() => setTab('album')} /> : null}
        </div>
        <div class="now-queue-list" data-vscroll="">
          {shown === 'album'
            ? <AlbumTab key={albumId} id={albumId} currentId={t.id} currentTitle={t.title} />
            : s.tracks.length > s.index + 1
              ? <TrackList tracks={s.tracks.slice(s.index + 1)} showArt onPlay={(i) => player.jump(s.index + 1 + i)} />
              : <EmptyState icon="radio" title="The queue is empty" text="Tube continues with a radio when this song ends." class="empty-compact" />}
        </div>
      </section>
    </ScreenFrame>
  )
}

function TabButton(props: { label: string; on: boolean; onClick(): void }) {
  return (
    <button
      type="button"
      class={'chip tab' + (props.on ? ' is-current' : '')}
      data-f=""
      tabIndex={-1}
      role="tab"
      aria-selected={props.on}
      onClick={props.onClick}
    >
      {props.label}
    </button>
  )
}

/** The album of the playing song. Picking a track plays the album from there. */
function AlbumTab(props: { id: string; currentId: string; currentTitle: string }) {
  const { api, player } = useApp()
  const state = useAsync<Collection>(() => api.album(props.id), [props.id])
  return (
    <Loader state={state}>
      {(c) => (
        <>
          <div class="tab-head">
            <div class="tab-head-title">{c.title}</div>
            <div class="tab-head-sub">{c.subtitle}</div>
          </div>
          <TrackList tracks={c.tracks} currentId={albumTrackId(c, props.currentId, props.currentTitle)} onPlay={(i) => player.play(c.tracks, i)} />
        </>
      )}
    </Loader>
  )
}

/**
 * The album row of the playing song. A song played from search or a radio is often a different
 * upload of the same recording (another id), so fall back to the title.
 */
function albumTrackId(c: Collection, id: string, title: string): string | undefined {
  const norm = (s: string) => s.toLowerCase().replace(/\s+/g, ' ').trim()
  for (let i = 0; i < c.tracks.length; i++) if (c.tracks[i].id === id) return id
  for (let i = 0; i < c.tracks.length; i++) if (norm(c.tracks[i].title) === norm(title)) return c.tracks[i].id
  return undefined
}
