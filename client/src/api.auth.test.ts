import { afterEach, describe, expect, it, vi } from 'vitest'

afterEach(() => { vi.unstubAllGlobals(); vi.resetModules() })

async function load(key: string | null) {
  vi.resetModules()
  const m = new Map<string, string>()
  vi.stubGlobal('localStorage', { getItem: (k: string) => m.get(k) ?? null, setItem: (k: string, v: string) => void m.set(k, v), removeItem: (k: string) => void m.delete(k), length: 0, key: () => null })
  vi.stubGlobal('window', { __TRANSIT_DEVICE__: key })
  return import('./api')
}

describe('PIN gate in the API layer', () => {
  it('browsers: no header, credentials include, media URLs untouched', async () => {
    const { Api, setMediaToken } = await load(null)
    setMediaToken('tok')
    const calls: Array<[string, RequestInit]> = []
    vi.stubGlobal('fetch', (u: string, i: RequestInit) => { calls.push([u, i]); return Promise.resolve(new Response('{}', { status: 200 })) })
    const api = new Api('http://s:7336')
    await api.info()
    expect(calls[0][1].credentials).toBe('include')
    expect((calls[0][1].headers as Record<string, string>)['X-Transit-Device']).toBeUndefined()
    expect(api.streamUrl('IluRBvnYMoY')).toBe('http://s:7336/api/stream/IluRBvnYMoY')
  })

  it('TV: device header, credentials omit, ?tt= on stream and images, Content-Type kept on POST', async () => {
    const { Api, setMediaToken } = await load('devkey')
    setMediaToken('a b')
    const calls: Array<[string, RequestInit]> = []
    vi.stubGlobal('fetch', (u: string, i: RequestInit) => { calls.push([u, i]); return Promise.resolve(new Response('{}', { status: 200 })) })
    const api = new Api('http://s:7336')
    await api.logout()
    const h = calls[0][1].headers as Record<string, string>
    expect(h['X-Transit-Device']).toBe('devkey')
    expect(h['Content-Type']).toBe('application/json')
    expect(calls[0][1].credentials).toBe('omit')
    expect(api.streamUrl('IluRBvnYMoY')).toBe('http://s:7336/api/stream/IluRBvnYMoY?tt=a%20b')
    expect(api.img('https://i.ytimg.com/x', 100)).toContain('&tt=a%20b')
  })

  it('a gate 401 notifies, Tube account 401 does not', async () => {
    const { Api } = await load(null)
    const auth = await import('./ui/transit/src/auth/auth')
    const seen = vi.fn()
    auth.onUnauthorized(seen)
    const answer = (error: string) => vi.stubGlobal('fetch', () => Promise.resolve(new Response(JSON.stringify({ error }), { status: 401 })))
    answer('anonymous')
    await new Api('http://s').library().catch(() => undefined)
    expect(seen).not.toHaveBeenCalled()
    answer('Sign in to Tube')
    await new Api('http://s').library().catch(() => undefined)
    expect(seen).toHaveBeenCalled()
  })
})
