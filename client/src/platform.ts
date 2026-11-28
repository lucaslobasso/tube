// Everything that differs between a browser, the Windows app and a Samsung TV lives here.

declare const __TIZEN__: boolean

/* eslint-disable @typescript-eslint/no-explicit-any */
const w = window as any

export const isTizen: boolean = __TIZEN__ || typeof w.tizen !== 'undefined'

/** The Windows app hosts this page in WebView2, which exposes chrome.webview. */
export const isWindowsApp: boolean = !isTizen && !!(w.chrome && w.chrome.webview)

/** The WebView2 message bridge in the Windows app (window caption, tray); null elsewhere. */
export const webviewBridge: { postMessage(m: unknown): void; addEventListener(t: 'message', l: (e: { data: unknown }) => void): void } | null =
  isWindowsApp ? w.chrome.webview : null

export type Action =
  | 'left' | 'right' | 'up' | 'down' | 'enter' | 'back'
  | 'playpause' | 'play' | 'pause' | 'stop' | 'rew' | 'ff' | 'prev' | 'next'

const KEYS: { [code: number]: Action } = {
  37: 'left', 38: 'up', 39: 'right', 40: 'down', 13: 'enter',
  10009: 'back', 27: 'back',
  10252: 'playpause', 415: 'play', 19: 'pause', 413: 'stop',
  412: 'rew', 417: 'ff', 10232: 'prev', 10233: 'next',
  // Keyboard media keys (desktop). In the Windows app these usually arrive through Media Session instead.
  179: 'playpause', 176: 'next', 177: 'prev', 178: 'stop',
}

/** On-screen keyboard keys of the Samsung IME. */
export const IME_DONE = 65376
export const IME_CANCEL = 65385

export function actionFor(e: KeyboardEvent): Action | null {
  const a = KEYS[e.keyCode]
  if (a) return a
  if (!isTizen) {
    if (e.keyCode === 32) return 'playpause'
    if (e.keyCode === 8) return 'back'
  }
  return null
}

/** Media keys are only delivered to a Tizen app after it asks for them. */
export function registerRemoteKeys(): void {
  if (!isTizen) return
  try {
    w.tizen.tvinputdevice.registerKeyBatch([
      'MediaPlayPause', 'MediaPlay', 'MediaPause', 'MediaStop',
      'MediaRewind', 'MediaFastForward', 'MediaTrackPrevious', 'MediaTrackNext',
    ])
  } catch (e) {
    // Older firmware: the arrow, enter and back keys still work without this.
  }
}

/**
 * Back on the first screen. On a TV with music playing the app goes to the background and
 * keeps playing (config.xml enables background support); otherwise it exits.
 */
export function leaveApp(playing: boolean): void {
  if (!isTizen) return
  try {
    const app = w.tizen.application.getCurrentApplication()
    if (playing) app.hide()
    else app.exit()
  } catch (e) {
    // nothing else to do
  }
}

/** Sends a message to the Windows app (tray tooltip and menu). No-op elsewhere. */
export function postToHost(msg: object): void {
  if (!isWindowsApp) return
  try {
    w.chrome.webview.postMessage(msg)
  } catch (e) {
    // host gone
  }
}

/** Commands from the Windows app's tray menu. */
export function onHostMessage(fn: (cmd: string) => void): void {
  if (!isWindowsApp) return
  postToHost({ type: 'hello' }) // the host answers with the low consumption setting
  w.chrome.webview.addEventListener('message', (e: { data: unknown }) => {
    if (typeof e.data === 'string') fn(e.data)
  })
}
