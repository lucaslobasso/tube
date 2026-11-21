import { render } from 'preact'
import { isTizen } from './platform'
import { App } from './ui/app'
// transit-ui first (fonts, tokens, Station accent, components, shell nav), then Station's own styles.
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
