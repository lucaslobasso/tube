import { useState } from 'preact/hooks'
import { Api, normalizeServer } from '../../api'
import { setLow, useLow } from '../../low'
import { isTizen, isWindowsApp } from '../../platform'
import { VERSION } from '../../version'
import { useApp, ScreenFrame } from '../app'
import { Button, ErrorText, Icon, Loader, TextField, useAsync } from '../components'

export function Settings(props: { active: boolean }) {
  const { api, server, setServer } = useApp()
  const info = useAsync(() => api.info(), [api])
  const [text, setText] = useState(server)
  const [status, setStatus] = useState('')
  const [failed, setFailed] = useState(false)
  const low = useLow()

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
                    : <span class="kv-val"><ErrorText text="yt-dlp is missing on the server, so songs cannot play. See the README." /></span>}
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
            <p class="hint">The Windows app's server is set in <span class="no-liga">station.json</span> next to Station.exe.</p>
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
            <div class="kv"><span class="kv-key">Station</span><span class="kv-val no-liga">{VERSION}</span></div>
            <div class="kv"><span class="kv-key">Running as</span><span class="kv-val">{platform}</span></div>
          </div>
        </section>
      </div>
    </ScreenFrame>
  )
}
