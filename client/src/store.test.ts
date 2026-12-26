import { afterEach, describe, expect, it, vi } from 'vitest'
import { loadServer, loadVol, migrateOldKeys, saveVol } from './store'

function fakeStorage(init: Record<string, string>) {
  const m = new Map(Object.entries(init))
  return {
    get length() { return m.size },
    key: (i: number) => Array.from(m.keys())[i] ?? null,
    getItem: (k: string) => (m.has(k) ? (m.get(k) as string) : null),
    setItem: (k: string, v: string) => void m.set(k, v),
    removeItem: (k: string) => void m.delete(k),
    dump: () => { const o: Record<string, string> = {}; m.forEach((v, k) => { o[k] = v }); return o },
  }
}

afterEach(() => vi.unstubAllGlobals())

describe('migrateOldKeys', () => {
  it('copies tunebox:* to tube:* and removes the old keys', () => {
    const ls = fakeStorage({ 'tunebox:server': 'http://a:7336', 'tunebox:volume': '0.5', other: 'x' })
    vi.stubGlobal('localStorage', ls)
    migrateOldKeys()
    expect(ls.dump()).toEqual({ 'tube:server': 'http://a:7336', 'tube:volume': '0.5', other: 'x' })
    expect(loadServer()).toBe('http://a:7336')
  })
  it('copies station:* to tube:*, preferring it over tunebox:*', () => {
    const ls = fakeStorage({ 'tunebox:server': 'oldest', 'station:server': 'old', 'station:low': '1' })
    vi.stubGlobal('localStorage', ls)
    migrateOldKeys()
    expect(ls.dump()).toEqual({ 'tube:server': 'old', 'tube:low': '1' })
  })
  it('keeps an existing tube:* value', () => {
    const ls = fakeStorage({ 'tunebox:server': 'old', 'station:server': 'older', 'tube:server': 'new' })
    vi.stubGlobal('localStorage', ls)
    migrateOldKeys()
    expect(ls.dump()).toEqual({ 'tube:server': 'new' })
  })
  it('does nothing without storage', () => {
    expect(() => migrateOldKeys()).not.toThrow()
  })
})

describe('low mode', () => {
  it('defaults to off and round-trips', async () => {
    const { loadLowMode, saveLowMode } = await import('./store')
    const ls = fakeStorage({})
    vi.stubGlobal('localStorage', ls)
    expect(loadLowMode()).toBe(false)
    saveLowMode(true)
    expect(ls.dump()).toEqual({ 'tube:low': '1' })
    expect(loadLowMode()).toBe(true)
    saveLowMode(false)
    expect(loadLowMode()).toBe(false)
  })
  it('survives a throwing localStorage', async () => {
    const { loadLowMode, saveLowMode } = await import('./store')
    vi.stubGlobal('localStorage', { getItem: () => { throw new Error('x') }, setItem: () => { throw new Error('x') }, removeItem: () => { throw new Error('x') }, length: 0, key: () => null })
    expect(loadLowMode()).toBe(false)
    expect(() => saveLowMode(true)).not.toThrow()
  })
})

describe('loadVol', () => {
  it('defaults to 0.5', () => {
    vi.stubGlobal('localStorage', fakeStorage({}))
    expect(loadVol(false)).toBe(0.5)
  })
  it('migrates the legacy linear volume by cube root', () => {
    vi.stubGlobal('localStorage', fakeStorage({ 'tube:volume': '0.125' }))
    expect(loadVol(false)).toBe(0.5)
    vi.stubGlobal('localStorage', fakeStorage({ 'tube:volume': '0.06' }))
    expect(loadVol(false)).toBe(0.39)
  })
  it('migrates tunebox:volume through the key migration', () => {
    vi.stubGlobal('localStorage', fakeStorage({ 'tunebox:volume': '0.343' }))
    migrateOldKeys()
    expect(loadVol(false)).toBe(0.7)
  })
  it('prefers vol over the legacy volume', () => {
    vi.stubGlobal('localStorage', fakeStorage({ 'tube:vol': '0.3', 'tube:volume': '1' }))
    expect(loadVol(false)).toBe(0.3)
  })
  it('is always full on the TV, which has no slider', () => {
    vi.stubGlobal('localStorage', fakeStorage({}))
    expect(loadVol(true)).toBe(1)
    vi.stubGlobal('localStorage', fakeStorage({ 'tube:vol': '0.5' }))
    expect(loadVol(true)).toBe(1)
  })
  it('never opens silent', () => {
    vi.stubGlobal('localStorage', fakeStorage({}))
    saveVol(0)
    expect(loadVol(false)).toBe(0.5)
    saveVol(0.04)
    expect(loadVol(false)).toBe(0.5)
    saveVol(0.05)
    expect(loadVol(false)).toBe(0.05)
    vi.stubGlobal('localStorage', fakeStorage({ 'tube:volume': '0' }))
    expect(loadVol(false)).toBe(0.5)
  })
})
