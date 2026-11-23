import { render } from 'preact'
import { isTizen } from './platform'
import { App } from './ui/app'
// transit-ui first (fonts, tokens, accent, components, shell nav), then Tube's own styles.
// The vendored brand (accent, mark, icons) is still transit-ui's "station" app until transit-ui renames it.
import './ui/transit/src/fonts.css'
import './ui/transit/src/tokens.css'
import './ui/transit/src/accent.css'
import './ui/transit/src/base.css'
import './ui/transit/src/nav.css'
import './ui/styles.css'

// The TV layout (rail, wider rings, root size) is pure CSS on html.tv: set it before first paint.
if (isTizen) document.documentElement.classList.add('tv', 'keys')

const root = document.getElementById('app')
if (root) render(<App />, root)
