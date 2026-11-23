// TV app updates: the shared transit-ui update UI (ui/transit/src/shell/update.tsx, loader in
// shells/tizen/boot.js) wired to Tube's toast, key hook and focus scopes. Inert on the web.
// Wrappers, not direct references: app.tsx imports this module, so its exports are not ready
// while this one evaluates.

import { createUpdateUi } from './transit/src/shell/update'
import { useKeys } from './app'
import { showToast } from './overlays'
import { focusEl, focusFirst, popScope, pushScope } from './focus'

export const { UpdateHost, TvAppPanel, checkForUpdates } = createUpdateUi({
  useToast: () => (text) => showToast(text),
  useKeys: (handler, active) => useKeys((a) => handler(a), active),
  pushScope: (el) => pushScope(el),
  popScope: (el) => popScope(el),
  focusFirst: () => focusFirst(),
  focusEl: (el) => focusEl(el),
})
