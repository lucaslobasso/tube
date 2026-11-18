import { artistNames } from '../../player'
import { useApp, useKeys, ScreenFrame } from '../app'
import { Art, TrackList } from '../components'
import { focused } from '../focus'
import { Ctl, PlayButton, Progress, usePlayerState } from '../PlayerBar'

export function NowPlaying(props: { active: boolean }) {
  const { player, nav } = useApp()
  const s = usePlayerState()
  const t = s.index >= 0 ? s.tracks[s.index] : null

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

  const upNext = s.tracks.slice(s.index + 1)
  const artist = t.artists.length && t.artists[0].id ? t.artists[0] : null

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
            {t.album && t.album.id
              ? <> • <a class="link" data-f="" tabIndex={-1} onClick={() => nav.push({ name: 'album', id: t.album!.id })}>{t.album.name}</a></>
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
        <h2 class="shelf-title">Up next</h2>
        <div class="now-queue-list" data-vscroll="">
          {upNext.length
            ? <TrackList tracks={upNext} showArt onPlay={(i) => player.jump(s.index + 1 + i)} />
            : <p class="hint">The queue is empty. Tunebox continues with a radio when it ends.</p>}
        </div>
      </section>
    </ScreenFrame>
  )
}
