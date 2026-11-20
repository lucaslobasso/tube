import { defineConfig } from 'vitest/config'
import { readFileSync } from 'node:fs'

// One version source: package.json.
const version = JSON.parse(readFileSync(new URL('./package.json', import.meta.url), 'utf8')).version as string

export default defineConfig({
  define: { __TIZEN__: 'false', __APP_VERSION__: JSON.stringify(version) },
  test: { include: ['src/**/*.test.ts'], environment: 'node' },
})
