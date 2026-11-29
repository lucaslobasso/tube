import { useEffect, useState } from 'preact/hooks'
import type { AccountStatus } from '../api'
import { formatCountdown, isLoginAvailable, refreshAccount, setAccountFromStatus, useAccount } from '../account'
import { useApp } from './app'
import { Button, ErrorText, Icon } from './components'
import { showToast } from './overlays'

const POLL_MS = 3000

/**
 * The Google sign-in, as one block for Settings > Account: Sign in button, then the code to enter
 * on a phone or computer (device flow) while the server waits, then Sign out. Remote friendly:
 * every action is a focusable button.
 */
export function AccountSignIn() {
  const { api } = useApp()
  const acct = useAccount()
  const [status, setStatus] = useState<AccountStatus | null>(null)
  const [avail, setAvail] = useState(isLoginAvailable())
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [now, setNow] = useState(Date.now())

  const take = (st: AccountStatus) => {
    setStatus(st)
    setAvail(st.loginAvailable)
    setAccountFromStatus(st)
  }

  // Once on open: the server's view (login configured? a sign-in already waiting?).
  useEffect(() => {
    let live = true
    refreshAccount(api).then((st) => { if (live) { setStatus(st); setAvail(st.loginAvailable) } }, () => undefined)
    return () => { live = false }
  }, [api])

  // While pending: poll every 3 s (a timeout chain), tick the countdown every second.
  const pending = acct.state === 'pending'
  useEffect(() => {
    if (!pending) return
    let live = true
    let timer = 0
    const poll = () => {
      timer = window.setTimeout(() => {
        refreshAccount(api).then((st) => {
          if (!live) return
          setStatus(st)
          if (st.state === 'signedIn') showToast(st.name ? 'Signed in as ' + st.name : 'Signed in')
          else if (st.state === 'pending') poll()
          else if (st.error) setError(st.error)
        }, () => { if (live) poll() })
      }, POLL_MS)
    }
    poll()
    const tick = window.setInterval(() => setNow(Date.now()), 1000)
    return () => { live = false; window.clearTimeout(timer); window.clearInterval(tick) }
  }, [api, pending])

  const start = () => {
    setBusy(true)
    setError('')
    api.login().then(take, (e: Error) => setError(e.message)).then(() => setBusy(false))
  }
  const stop = () => {
    setBusy(true)
    setError('')
    api.logout().then(take, (e: Error) => setError(e.message)).then(() => setBusy(false))
  }

  if (acct.state === 'signedIn') {
    return (
      <div class="signin">
        <p class="field-hint">Home and Library are your own, and songs can be liked and added to playlists.</p>
        <div class="settings-row"><Button onClick={stop}><Icon name="user" />Sign out</Button></div>
        {error ? <p class="field-hint" role="alert"><ErrorText text={error} /></p> : null}
      </div>
    )
  }

  if (pending) {
    const left = status && status.expiresAt ? formatCountdown(status.expiresAt, now) : ''
    return (
      <div class="signin">
        <p class="field-hint">On your phone or computer go to</p>
        <div class="signin-url no-liga">{status && status.verificationUrl ? status.verificationUrl : '…'}</div>
        <p class="field-hint">and enter this code</p>
        <div class="signin-code no-liga" aria-live="polite">{status && status.userCode ? status.userCode : '…'}</div>
        <p class="field-hint" role="status">{left ? 'Waiting for sign-in. The code expires in ' + left + '.' : 'Waiting for sign-in.'}</p>
        <div class="settings-row"><Button onClick={stop} first>Cancel</Button></div>
        {error ? <p class="field-hint" role="alert"><ErrorText text={error} /></p> : null}
      </div>
    )
  }

  if (!avail) {
    return (
      <p class="field-hint">
        Google sign-in is not set up on the server. Set <span class="no-liga">TUBE_GOOGLE_CLIENT_ID</span> and{' '}
        <span class="no-liga">TUBE_GOOGLE_CLIENT_SECRET</span> (see the README).
      </p>
    )
  }

  return (
    <div class="signin">
      <p class="field-hint">Sign in to get your own Home, a Library tab, likes and playlists.</p>
      <div class="settings-row"><Button onClick={start} primary>{busy ? 'Starting…' : <><Icon name="user" />Sign in with Google</>}</Button></div>
      {error ? <p class="field-hint" role="alert"><ErrorText text={error} /></p> : null}
    </div>
  )
}
