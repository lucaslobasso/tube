// Small persistent settings. localStorage can throw (private mode, quota); never let that break the app.

const KEY = 'tube:'
// Deprecated: the app's former names, newest first (Station until 0.1.0, Tunebox before that).
const OLD_KEYS = ['station:', 'tunebox:']

/** One-time: copy station:* and tunebox:* to tube:* (when absent; the newer name wins) and drop the old keys. */
export function migrateOldKeys(): void {
  try {
    for (const prefix of OLD_KEYS) {
      const old: string[] = []
      for (let i = 0; i < localStorage.length; i++) {
        const k = localStorage.key(i)
        if (k && k.indexOf(prefix) === 0) old.push(k)
      }
      for (const k of old) {
        const nk = KEY + k.slice(prefix.length)
        if (localStorage.getItem(nk) === null) localStorage.setItem(nk, localStorage.getItem(k) as string)
        localStorage.removeItem(k)
      }
    }
  } catch (e) {
    // not fatal
  }
}

migrateOldKeys()

function read(name: string): string | null {
  try {
    return localStorage.getItem(KEY + name)
  } catch (e) {
    return null
  }
}

function write(name: string, value: string | null): void {
  try {
    if (value === null) localStorage.removeItem(KEY + name)
    else localStorage.setItem(KEY + name, value)
  } catch (e) {
    // not fatal
  }
}

export function loadServer(): string | null {
  return read('server')
}

export function saveServer(url: string | null): void {
  write('server', url)
}

/** The saved volume. A saved (near) zero starts at full volume: the app should never open silent. */
export function loadVolume(): number {
  const v = parseFloat(read('volume') || '')
  return v >= 0.05 && v <= 1 ? v : 1
}

export function saveVolume(v: number): void {
  write('volume', String(v))
}

/** Low consumption mode (lower audio quality, smaller art, no preloading). Off by default. */
export function loadLowMode(): boolean {
  return read('low') === '1'
}

export function saveLowMode(on: boolean): void {
  write('low', on ? '1' : null)
}
