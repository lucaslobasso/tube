import { useState } from 'preact/hooks'
import type { ArtistPage, Collection, Lyrics } from '../../api'
import { artistNames } from '../../player'
import { useApp, ScreenFrame } from '../app'
import { Art, Button, EmptyState, ErrorText, Icon, Loader, TabButton, Tabs, Tile, TrackList, useAsync } from '../components'
import { albumsShelf } from '../artistTabs'
import { Ctl, PlayButton, SeekBar, usePlayerState } from '../PlayerBar'
import { useAccount, useRating } from '../../account'
import { DISLIKE_ICON, LIKE_ICON, LIKED_ICON, openPlaylistPicker, openTrackMenu, useRate } from '../overlays'

type Tab = 'next' | 'lyrics' | 'album' | 'artist'

export function NowPlaying(props: { active: boolean }) {
  const { api, player, nav } = useApp()
  const s = usePlayerState()
  const t = s.index >= 0 ? s.tracks[s.index] : null
  const [tab, setTab] = useState<Tab>('next')
  const signedIn = useAccount().state === 'signedIn'
  const rating = useRating(signedIn && t ? t.id : undefined, (id) => api.likeStatus(id).then((r) => r.rating))
  const doRate = useRate()
  const info = useAsync(() => (t ? api.trackInfo(t.id) : Promise.resolve(null)), [t ? t.id : ''])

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

  const ti = info.data || null
  const artist = t.artists.length && t.artists[0].id ? t.artists[0] : ti && ti.artist && ti.artist.id ? ti.artist : null
  const albumId = t.album && t.album.id ? t.album.id : ti && ti.album && ti.album.id ? ti.album.id : ''
  const albumName = t.album && t.album.id ? t.album.name : ti && ti.album ? ti.album.name : ''
  const hasLyrics = !!(ti && ti.lyrics)
  const avail: Tab[] = ['next']
  if (hasLyrics) avail.push('lyrics')
  if (albumId) avail.push('album')
  if (artist) avail.push('artist')
  const shown: Tab = avail.indexOf(tab) >= 0 ? tab : 'next'
  const repeatTitle = s.repeat === 'one' ? 'Repeat: this song' : s.repeat === 'off' ? 'Repeat: off' : 'Repeat: all'

  return (
    <ScreenFrame active={props.active} class="now" fixed>
      <div class="now-main">
        <Art src={t.thumb} px={720} class="now-art" />
        <div class="now-info">
          <h1 class="now-title">{t.title}</h1>
          <div class="now-sub">
            {artist
              ? <a class="link" data-f="" tabIndex={-1} onClick={() => nav.push({ name: 'artist', id: artist.id })}>{artistNames(t)}</a>
              : artistNames(t)}
            {albumId
              ? <> · <a class="link" data-f="" tabIndex={-1} onClick={() => nav.push({ name: 'album', id: albumId })}>{albumName}</a></>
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
        <Tabs>
          <TabButton label="Up next" on={shown === 'next'} onClick={() => setTab('next')} />
          {hasLyrics ? <TabButton label="Lyrics" on={shown === 'lyrics'} onClick={() => setTab('lyrics')} /> : null}
          {albumId ? <TabButton label="Album" on={shown === 'album'} onClick={() => setTab('album')} /> : null}
          {artist ? <TabButton label="Artist" on={shown === 'artist'} onClick={() => setTab('artist')} /> : null}
        </Tabs>
        <div class="now-queue-list" data-vscroll="">
          {shown === 'lyrics'
            ? <LyricsTab key={t.id} id={t.id} />
            : shown === 'artist' && artist
              ? <ArtistAlbumsTab key={artist.id} id={artist.id} />
              : shown === 'album'
            ? <AlbumTab key={albumId} id={albumId} currentId={t.id} currentTitle={t.title} />
            : s.tracks.length > s.index + 1
              ? <TrackList tracks={s.tracks.slice(s.index + 1)} showArt onPlay={(i) => player.jump(s.index + 1 + i)} />
              : <EmptyState icon="radio" title="The queue is empty" text="Tube continues with a radio when this song ends." class="empty-compact" />}
        </div>
      </section>
    </ScreenFrame>
  )
}

/** Up/Down scroll the lyrics while there is more to see (the remote has no wheel); at the ends the key moves focus as usual. */
function scrollLyrics(e: KeyboardEvent) {
  if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return
  const box = (e.currentTarget as HTMLElement).closest('[data-vscroll]') as HTMLElement | null
  if (!box) return
  const dir = e.key === 'ArrowDown' ? 1 : -1
  const atEnd = dir > 0 ? box.scrollTop + box.clientHeight >= box.scrollHeight - 2 : box.scrollTop <= 0
  if (atEnd) return
  e.preventDefault()
  e.stopPropagation()
  box.scrollTop += dir * box.clientHeight * 0.8
}

/** The lyrics of the playing song: a focusable block, so Up/Down on the remote scroll it. */
function LyricsTab(props: { id: string }) {
  const { api } = useApp()
  const state = useAsync<Lyrics | null>(() => api.lyrics(props.id), [props.id])
  return (
    <Loader state={state}>
      {(l) => l && l.text
        ? (
          <div class="lyrics" data-f="" data-f-first="" tabIndex={-1} onKeyDown={scrollLyrics}>
            <div class="lyrics-text">{l.text}</div>
            {l.source ? <div class="lyrics-source">{l.source}</div> : null}
          </div>
        )
        : <EmptyState icon="music" title="No lyrics for this song" class="empty-compact" />}
    </Loader>
  )
}

/** The albums of the playing song's artist; tapping one opens it. */
function ArtistAlbumsTab(props: { id: string }) {
  const { api } = useApp()
  const state = useAsync<ArtistPage>(() => api.artist(props.id), [props.id])
  return (
    <Loader state={state}>
      {(a) => {
        const sh = albumsShelf(a.shelves)
        return sh && sh.items.length
          ? <div class="shelf-grid shelf-grid-compact">{sh.items.map((c, i) => <Tile key={c.kind + c.id + i} card={c} />)}</div>
          : <EmptyState icon="music" title="No albums for this artist" class="empty-compact" />
      }}
    </Loader>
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
