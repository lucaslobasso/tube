// The app version. One source: client/package.json, injected by Vite (`define` in the Vite and
// Vitest configs). The Tizen config.xml and the Windows app take the same number at build time.

declare const __APP_VERSION__: string

export const VERSION: string = __APP_VERSION__
