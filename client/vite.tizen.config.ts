import { defineConfig } from 'vite'
import preact from '@preact/preset-vite'

// Tizen build. A Tizen app runs from file://, where module scripts are blocked, so this
// emits one classic script (IIFE) lowered to the Chromium 63 engine of Tizen 5.0.
export default defineConfig({
  plugins: [preact()],
  define: { __TIZEN__: 'true', 'process.env.NODE_ENV': '"production"' },
  build: {
    outDir: 'dist-tizen/build',
    target: 'chrome63',
    cssTarget: 'chrome63',
    lib: {
      entry: 'src/main.tsx',
      formats: ['iife'],
      name: 'Tunebox',
      fileName: () => 'app.js',
      cssFileName: 'app',
    },
  },
})
