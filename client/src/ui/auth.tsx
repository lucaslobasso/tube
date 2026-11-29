// PIN gate UI (transit-ui src/auth): Settings > Account / Users, wired to Tube's key hook and focus scopes.
// Wrappers, not direct references: app.tsx imports this module, so its exports are not ready while this
// one evaluates (same as update.tsx).

import type { ComponentChildren } from 'preact'
import { useEffect, useState } from 'preact/hooks'
import { setMediaToken } from '../api'
import { deviceKey } from './transit/src/shell/shell'
import { keepMediaToken } from './transit/src/auth/auth'
import { createAuthUi } from './transit/src/auth/panels'
import { useKeys } from './app'
import { focusEl, focusFirst, popScope, pushScope } from './focus'

export const { AccountPanel, UsersPanel } = createAuthUi({
  useKeys: (handler, active) => useKeys((a) => handler(a), active),
  pushScope: (el) => pushScope(el),
  popScope: (el) => popScope(el),
  focusFirst: () => focusFirst(),
  focusEl: (el) => focusEl(el),
})

/**
 * The installed TV app (device key): <img> / <audio> cannot send the key header, so their URLs carry a
 * short-lived ?tt= token (Api.img / Api.streamUrl). Holds the app until the first token answer so no
 * image is requested without it. Browsers and the Windows app (the host adds the header) pass straight through.
 */
export function MediaTokenHold(props: { server: string; children?: ComponentChildren }) {
  const key = deviceKey()
  const [ready, setReady] = useState(!key)
  useEffect(() => {
    if (!key) return
    const stop = keepMediaToken(props.server, key, (t) => {
      setMediaToken(t ? t.token : null)
      setReady(true)
    })
    return () => { stop(); setMediaToken(null) }
  }, [props.server, key])
  return <>{ready ? props.children : null}</>
}
