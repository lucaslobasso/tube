import { afterEach, describe, expect, it, vi } from 'vitest'
import { loadServer, migrateOldKeys } from './store'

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
  it('copies tunebox:* to station:* and removes the old keys', () => {
    const ls = fakeStorage({ 'tunebox:server': 'http://a:7336', 'tunebox:volume': '0.5', other: 'x' })
    vi.stubGlobal('localStorage', ls)
    migrateOldKeys()
    expect(ls.dump()).toEqual({ 'station:server': 'http://a:7336', 'station:volume': '0.5', other: 'x' })
    expect(loadServer()).toBe('http://a:7336')
  })
  it('keeps an existing station:* value', () => {
    const ls = fakeStorage({ 'tunebox:server': 'old', 'station:server': 'new' })
    vi.stubGlobal('localStorage', ls)
    migrateOldKeys()
    expect(ls.dump()).toEqual({ 'station:server': 'new' })
  })
  it('does nothing without storage', () => {
    expect(() => migrateOldKeys()).not.toThrow()
  })
})
