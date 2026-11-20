import { defineConfig } from 'vitest/config'

export default defineConfig({
  define: { __TIZEN__: 'false' },
  test: { include: ['src/**/*.test.ts'], environment: 'node' },
})
