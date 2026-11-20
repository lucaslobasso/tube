import { defineConfig } from 'vite'
import preact from '@preact/preset-vite'
import { readFileSync } from 'node:fs'

// One version source: package.json.
const version = JSON.parse(readFileSync(new URL('./package.json', import.meta.url), 'utf8')).version as string

// Web build: served by the Station server (STATION_WEB) and shown by the Windows app.
// `npm run dev` proxies /api to a server on localhost:7336.
export default defineConfig({
  plugins: [preact()],
  define: { __TIZEN__: 'false', __APP_VERSION__: JSON.stringify(version) },
  build: { outDir: 'dist', target: 'es2017', cssTarget: 'chrome63' },
  server: { proxy: { '/api': 'http://localhost:7336' } },
})
