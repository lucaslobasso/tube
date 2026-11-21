import { afterEach, describe, expect, it, vi } from 'vitest'

function storage() {
  const m = new Map<string, string>()
  return {
    get length() { return m.size },
    key: (i: number) => Array.from(m.keys())[i] ?? null,
    getItem: (k: string) => (m.has(k) ? (m.get(k) as string) : null),
    setItem: (k: string, v: string) => void m.set(k, v),
    removeItem: (k: string) => void m.delete(k),
  }
}

afterEach(() => { vi.unstubAllGlobals(); vi.resetModules() })

async function load() {
  vi.resetModules()
  vi.stubGlobal('localStorage', storage())
  const low = await import('./low')
  const { Api } = await import('./api')
  return { low, api: new Api('http://s:7336') }
}

describe('low consumption', () => {
  it('adds q=low to stream and prepare URLs only when on', async () => {
    const { low, api } = await load()
    expect(api.streamUrl('abc')).toBe('http://s:7336/api/stream/abc')
    low.setLow(true)
    expect(api.streamUrl('abc')).toBe('http://s:7336/api/stream/abc?q=low')
    low.setLow(false)
    expect(api.streamUrl('abc')).toBe('http://s:7336/api/stream/abc')
  })
  it('shrinks art through one factor', async () => {
    const { low } = await load()
    const normal = [300, 400, 720, 120, 512].map(low.artPx)
    expect(normal).toEqual([300, 400, 720, 120, 512])
    low.setLow(true)
    expect([300, 400, 720, 120, 512].map(low.artPx)).toEqual([150, 200, 300, 120, 256])
  })
  it('notifies listeners and persists', async () => {
    const { low } = await load()
    const seen: boolean[] = []
    const off = low.onLowChange((o) => seen.push(o))
    low.setLow(true, true)
    low.setLow(true, true)
    low.setLow(false, true)
    off()
    low.setLow(true, true)
    expect(seen).toEqual([true, false])
    expect(localStorage.getItem('station:low')).toBe('1')
  })
})
