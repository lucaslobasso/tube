import { useMemo, useState } from 'preact/hooks'
import { Api, normalizeServer } from '../../api'
import { setLow, useLow } from '../../low'
import { isTizen, isWindowsApp } from '../../platform'
import { VERSION } from '../../version'
import { accountLabel, setAccountFromInfo, useAccount } from '../../account'
import { useApp, ScreenFrame } from '../app'
import { AccountSignIn } from '../SignIn'
import { TvAppPanel } from '../update'
import { AccountPanel, UsersPanel } from '../auth'
import { createAuthClient } from '../transit/src/auth/auth'
import { deviceKey } from '../transit/src/shell/shell'
import { Button, ErrorText, Icon, Loader, TextField, useAsync } from '../components'

export function Settings(props: { active: boolean }) {
  const { api, server, setServer } = useApp()
  const info = useAsync(() => api.info().then((i) => { setAccountFromInfo(i); return i }), [api])
  const acct = useAccount()
  const [text, setText] = useState(server)
  const [status, setStatus] = useState('')
  const [failed, setFailed] = useState(false)
  const low = useLow()
  const auth = useMemo(() => createAuthClient(server, deviceKey()), [server])

  const save = () => {
    const url = normalizeServer(text)
    if (!url) {
      setStatus('Type an address such as 192.168.1.20:7336.')
      setFailed(true)
      return
    }
    setStatus('Checking ' + url + '...')
    setFailed(false)
    new Api(url).info().then(() => setServer(url), (e: Error) => {
      setStatus(e.message)
      setFailed(true)
    })
  }

  const platform = isTizen ? 'Samsung TV' : isWindowsApp ? 'Windows app' : 'Web browser'

  return (
    <ScreenFrame active={props.active}>
      <h1 class="page-title">Settings</h1>
      <div class="settings">
        <section class="panel">
          <h2 class="panel-title"><Icon name="user" />Account</h2>
          <div class="panel-rows">
            <div class="kv">
              <span class="kv-key">YouTube Music</span>
              {acct.state === 'expired'
                ? <span class="kv-val"><ErrorText text={accountLabel(acct)} /></span>
                : <span class={'kv-val' + (acct.state === 'signedIn' ? ' status-ok' : '')}>{acct.state === 'signedIn' ? <Icon name="check-circle" /> : null}{accountLabel(acct)}</span>}
            </div>
          </div>
          <AccountSignIn />
        </section>
        {/* PIN gate (transit-ui): who is signed in to the app, and the users shared by all transit apps. */}
        <AccountPanel client={auth} />
        <UsersPanel client={auth} />
        <section class="panel">
          <h2 class="panel-title"><Icon name="server" />Server</h2>
          <Loader state={info}>
            {(i) => (
              <div class="panel-rows">
                <div class="kv"><span class="kv-key">Address</span><span class="kv-val no-liga">{server}</span></div>
                <div class="kv"><span class="kv-key">Server version</span><span class="kv-val no-liga">{i.version}</span></div>
                <div class="kv">
                  <span class="kv-key">Playback</span>
                  {i.extractor
                    ? <span class="kv-val status-ok"><Icon name="check-circle" />Ready</span>
                    : <span class="kv-val"><ErrorText text="The server has no yt-resolver (TUBE_RESOLVER_URL), so songs cannot play. See the README." /></span>}
                </div>
              </div>
            )}
          </Loader>
          {isTizen || !isWindowsApp ? (
            <div class="panel-form">
              <div class="field-label">Use another server</div>
              <div class="settings-row">
                <TextField value={text} onInput={setText} onSubmit={save} placeholder="192.168.1.20:7336" icon="server" noLiga label="Server address" first />
                <Button onClick={save} primary>Use this server</Button>
              </div>
              {status ? <p class="field-hint" role="status">{failed ? <ErrorText text={status} /> : status}</p> : null}
            </div>
          ) : (
            <p class="hint">The Windows app's server is set in <span class="no-liga">tube.json</span> next to Tube.exe.</p>
          )}
        </section>
        <section class="panel">
          <h2 class="panel-title"><Icon name="music" />Low consumption</h2>
          <div class="settings-row">
            <Button onClick={() => setLow(!low)} primary={low} fk="low">{low ? 'On' : 'Off'}</Button>
          </div>
          <p class="field-hint">Lower audio quality, smaller artwork, no preloading. Applies from the next track.</p>
        </section>
        <section class="panel">
          <h2 class="panel-title"><Icon name="info" />About</h2>
          <div class="panel-rows">
            <div class="kv"><span class="kv-key">Tube</span><span class="kv-val no-liga">{VERSION}</span></div>
            <div class="kv"><span class="kv-key">Running as</span><span class="kv-val">{platform}</span></div>
          </div>
        </section>
        <TvAppPanel noServerText="Set the Tube server address above to get updates." />
      </div>
    </ScreenFrame>
  )
}
