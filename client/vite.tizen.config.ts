import { defineConfig } from 'vite'
import preact from '@preact/preset-vite'
import { readFileSync } from 'node:fs'

// One version source: package.json.
const version = JSON.parse(readFileSync(new URL('./package.json', import.meta.url), 'utf8')).version as string

// Tizen build. A Tizen app runs from file://, where module scripts are blocked, so this
// emits one classic script (IIFE) lowered to the Chromium 63 engine of Tizen 5.0.
export default defineConfig({
  plugins: [preact()],
  define: { __TIZEN__: 'true', __APP_VERSION__: JSON.stringify(version), 'process.env.NODE_ENV': '"production"' },
  // public/ (favicons, manifest) is for the web build; the TV app ships only what assemble.mjs copies.
  publicDir: false,
  build: {
    outDir: 'dist-tizen/build',
    target: 'chrome63',
    cssTarget: 'chrome63',
    lib: {
      entry: 'src/main.tsx',
      formats: ['iife'],
      name: 'Station',
      fileName: () => 'app.js',
      cssFileName: 'app',
    },
  },
})
