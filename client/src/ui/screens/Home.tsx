import { useEffect, useRef } from 'preact/hooks'
import { isLoginAvailable, setAccountFromInfo, useAccount } from '../../account'
import { useApp, ScreenFrame } from '../app'
import { Button, EmptyState, Icon, Loader, ShelfRow, ShelfSkeleton, useAsync } from '../components'

export function Home(props: { active: boolean }) {
  const { api, nav } = useApp()
  const acct = useAccount()
  // Learns whether Google sign-in exists on the server (Home is empty until you sign in).
  useAsync(() => api.info().then((i) => { setAccountFromInfo(i); return i }), [api])
  const needsSignIn = acct.state !== 'signedIn' && isLoginAvailable()
  // Refetched when the account changes (a live sign-in or sign-out), so no stale feed stays.
  const home = useAsync(() => api.home(), [api, acct.state === 'signedIn'])
  // Coming back to Home picks up what was played meanwhile (Recently played) and library changes.
  const wasActive = useRef(props.active)
  useEffect(() => {
    if (props.active && !wasActive.current) void home.reload()
    wasActive.current = props.active
  }, [props.active])
  return (
    <ScreenFrame active={props.active} onRefresh={home.reload}>
      <h1 class="page-title">Home</h1>
      <Loader state={home} skeleton={<ShelfSkeleton rows={3} />}>
        {(h) => h.shelves.length
          ? <>{h.shelves.map((s, i) => <ShelfRow key={s.title + i} title={s.title} items={s.items} first={i === 0} />)}</>
          : needsSignIn
            ? (
              <EmptyState icon="user" title="Sign in to see your music" text="Home shows what you played lately, your playlists, saved albums and artists. Sign in with Google in Settings to get started.">
                <Button first primary onClick={() => nav.tab({ name: 'settings' })}><Icon name="user" />Sign in with Google</Button>
              </EmptyState>
            )
            : (
              <EmptyState icon="music" title="Nothing on Home right now" text="YouTube Music sent an empty page. Search for something to play.">
                <Button first onClick={() => nav.tab({ name: 'search' })}><Icon name="search" />Search</Button>
              </EmptyState>
            )}
      </Loader>
    </ScreenFrame>
  )
}
