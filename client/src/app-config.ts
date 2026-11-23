// Tube's settings for the transit-ui TV shell (update UI, remote log, boot loader, .wgt).
// The values live in app-config.json, which shells/tizen/assemble.mjs also reads to write
// window.__transitApp into the TV index.html for boot.js. Import this module first (main.tsx):
// defineTransitApp() puts the config on window.__transitApp, where the shared modules read it.
// dbName and stateKey are not set here, so they default to `tube-ui` and `tube.shell`: those are
// the names installed TVs will keep their cached UI and rollback state under; never change them.
// storagePrefix is `tube:` (store.ts KEY), so the remote-log debug flag sits next to the other settings.
import config from './app-config.json'
import { defineTransitApp } from './ui/transit/src/shell/shell'

export const APP = defineTransitApp(config)
