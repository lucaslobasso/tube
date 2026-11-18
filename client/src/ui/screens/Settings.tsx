import { useState } from 'preact/hooks'
import { Api, normalizeServer } from '../../api'
import { isTizen, isWindowsApp } from '../../platform'
import { useApp, ScreenFrame } from '../app'
import { Button, Loader, TextField, useAsync } from '../components'

export const VERSION = '0.1.0'

export function Settings(props: { active: boolean }) {
  const { api, server, setServer } = useApp()
  const info = useAsync(() => api.info(), [api])
  const [text, setText] = useState(server)
  const [status, setStatus] = useState('')

  const save = () => {
    const url = normalizeServer(text)
    if (!url) return
    setStatus('Checking ' + url + '...')
    new Api(url).info().then(() => setServer(url), (e: Error) => setStatus(e.message))
  }

  return (
    <ScreenFrame active={props.active}>
      <h1 class="page-title">Settings</h1>
      <section class="settings">
        <h2 class="shelf-title">Server</h2>
        <Loader state={info}>
          {(i) => (
            <p class="hint">
              Connected to {server} (server {i.version}).{' '}
              {i.extractor ? 'Playback is ready.' : 'yt-dlp is missing on the server, so songs cannot play. See the README.'}
            </p>
          )}
        </Loader>
        {isTizen || !isWindowsApp ? (
          <>
            <div class="settings-row">
              <TextField value={text} onInput={setText} onSubmit={save} placeholder="192.168.1.20:7336" first />
              <Button onClick={save} primary>Use this server</Button>
            </div>
            <p class="hint">{status}</p>
          </>
        ) : (
          <p class="hint">The Windows app's server is set in tunebox.json next to Tunebox.exe.</p>
        )}
        <p class="hint">Tunebox {VERSION}</p>
      </section>
    </ScreenFrame>
  )
}
