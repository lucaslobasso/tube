// Small persistent settings. localStorage can throw (private mode, quota); never let that break the app.

const KEY = 'tunebox:'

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
