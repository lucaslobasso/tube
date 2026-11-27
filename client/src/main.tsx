import { render } from 'preact'
// First: puts Tube's TV shell settings on window.__transitApp before anything logs or reads the shell.
import './app-config'
import { installRemoteLog } from './ui/transit/src/shell/remote-log'
import { isTizen } from './platform'
import { App } from './ui/app'
// transit-ui first (fonts, tokens, accent, components, shell nav), then Tube's own styles.
import './ui/transit/src/fonts.css'
import './ui/transit/src/tokens.css'
import './ui/transit/src/accent.css'
import './ui/transit/src/base.css'
import './ui/transit/src/nav.css'
import './ui/styles.css'

declare const __TIZEN__: boolean
// Acrylic glass blur (transit-ui glass.web.css): web builds only. It uses backdrop-filter, which
// Chromium 63 lacks and the Tizen guard rejects, so the TV build drops this import; the TV keeps
// the no-blur glass from base.css.
if (!__TIZEN__) void import('./ui/transit/src/glass.web.css')

// Errors from the very start; sent once the server is known (TV only, or ?debugLog=1).
installRemoteLog()

// The TV layout (rail, wider rings, root size) is pure CSS on html.tv: set it before first paint.
if (isTizen) document.documentElement.classList.add('tv', 'keys')

const root = document.getElementById('app')
if (root) render(<App />, root)
