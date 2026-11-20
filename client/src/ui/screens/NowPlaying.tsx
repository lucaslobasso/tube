import { useState } from 'preact/hooks'
import type { Collection } from '../../api'
import { artistNames } from '../../player'
import { useApp, useKeys, ScreenFrame } from '../app'
import { Art, Loader, TrackList, useAsync } from '../components'
import { focused } from '../focus'
import { Ctl, PlayButton, Progress, usePlayerState } from '../PlayerBar'

type Tab = 'next' | 'album'

export function NowPlaying(props: { active: boolean }) {
  const { player, nav } = useApp()
  const s = usePlayerState()
  const t = s.index >= 0 ? s.tracks[s.index] : null
  const [tab, setTab] = useState<Tab>('next')

  // Left and right on the progress bar seek.
  useKeys((a) => {
    const f = focused()
    if (!f || f.getAttribute('data-fk') !== 'seek') return false
    if (a === 'left') player.skipBy(-10)
    else if (a === 'right') player.skipBy(10)
    else return false
    return true
  }, props.active)

  if (!t) {
    return (
      <ScreenFrame active={props.active}>
        <h1 class="page-title">Now playing</h1>
        <p class="hint">Nothing is playing. Pick something from Home or Search.</p>
      </ScreenFrame>
    )
  }

  const artist = t.artists.length && t.artists[0].id ? t.artists[0] : null
  const albumId = t.album && t.album.id ? t.album.id : ''
  const shown: Tab = tab === 'album' && albumId ? 'album' : 'next'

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
              ? <> • <a class="link" data-f="" tabIndex={-1} onClick={() => nav.push({ name: 'album', id: albumId })}>{t.album!.name}</a></>
              : null}
          </div>
          {s.error ? <div class="error-text">{s.error}</div> : null}
          <Progress focusable large />
          <div class="now-ctl">
            <Ctl icon="shuffle" title="Shuffle what's next" onClick={() => player.shuffle()} />
            <Ctl icon="prev" title="Previous" onClick={() => player.prev()} />
            <PlayButton s={s} large first />
            <Ctl icon="next" title="Next" onClick={() => player.next()} />
            <Ctl icon="repeat" title={'Repeat: ' + s.repeat} on={s.repeat !== 'off'} badge={s.repeat === 'one' ? '1' : undefined} onClick={() => player.cycleRepeat()} />
          </div>
        </div>
      </div>
      <section class="now-queue">
        <div class="tabs">
          <TabButton label="Up next" on={shown === 'next'} onClick={() => setTab('next')} />
          {albumId ? <TabButton label="Album" on={shown === 'album'} onClick={() => setTab('album')} /> : null}
        </div>
        <div class="now-queue-list" data-vscroll="">
          {shown === 'album'
            ? <AlbumTab key={albumId} id={albumId} currentId={t.id} currentTitle={t.title} />
            : s.tracks.length > s.index + 1
              ? <TrackList tracks={s.tracks.slice(s.index + 1)} showArt onPlay={(i) => player.jump(s.index + 1 + i)} />
              : <p class="hint">The queue is empty. Station continues with a radio when it ends.</p>}
        </div>
      </section>
    </ScreenFrame>
  )
}

function TabButton(props: { label: string; on: boolean; onClick(): void }) {
  return (
    <button type="button" class={'tab' + (props.on ? ' tab-on' : '')} data-f="" tabIndex={-1} onClick={props.onClick}>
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
