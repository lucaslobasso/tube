import { beforeEach, describe, expect, it } from 'vitest'
import {
  account, accountLabel, knownRating, markExpired, nextRating, onAccountChange, rate, resetAccount, setAccountFromInfo, takeExpiredToast,
} from './account'
import { isTubeServer } from './api'
import type { Rating } from './api'

beforeEach(() => resetAccount())

describe('account state', () => {
  it('reads /api/info; old servers without the field are anonymous', () => {
    setAccountFromInfo({ name: 'station', version: '0.1.0', extractor: true })
    expect(account()).toEqual({ state: 'anonymous', name: '' })
    setAccountFromInfo({ name: 'tube', version: '0.2.0', extractor: true, account: 'signedIn', accountName: 'Lucas' })
    expect(account()).toEqual({ state: 'signedIn', name: 'Lucas' })
    setAccountFromInfo({ name: 'tube', version: '0.2.0', extractor: true, account: 'expired', accountName: 'Lucas' })
    expect(account()).toEqual({ state: 'expired', name: '' })
  })

  it('notifies on change only', () => {
    const seen: string[] = []
    const off = onAccountChange((a) => seen.push(a.state))
    markExpired()
    markExpired()
    setAccountFromInfo({ name: 'tube', version: '1', extractor: true, account: 'signedIn' })
    off()
    markExpired()
    expect(seen).toEqual(['expired', 'signedIn'])
  })

  it('toasts the expiry once per session', () => {
    expect(takeExpiredToast('signedIn')).toBe(false)
    expect(takeExpiredToast('expired')).toBe(true)
    expect(takeExpiredToast('expired')).toBe(false)
  })

  it('labels the account for Settings', () => {
    expect(accountLabel({ state: 'signedIn', name: 'Lucas' })).toBe('Signed in as Lucas')
    expect(accountLabel({ state: 'signedIn', name: '' })).toBe('Signed in')
    expect(accountLabel({ state: 'expired', name: '' })).toBe('Sign-in expired')
    expect(accountLabel({ state: 'anonymous', name: '' })).toBe('Anonymous')
  })

  it('accepts the current and former server names', () => {
    expect(isTubeServer('tube')).toBe(true)
    expect(isTubeServer('station')).toBe(true)
    expect(isTubeServer('tunebox')).toBe(true)
    expect(isTubeServer('jellyfin')).toBe(false)
  })
})

describe('ratings', () => {
  it('pressing the same rating again takes it back', () => {
    expect(nextRating('none', 'like')).toBe('like')
    expect(nextRating('like', 'like')).toBe('none')
    expect(nextRating('like', 'dislike')).toBe('dislike')
    expect(nextRating('dislike', 'dislike')).toBe('none')
  })

  it('is optimistic and puts the old rating back on failure', async () => {
    const sent: Rating[] = []
    let ok = true
    const send = (_id: string, r: Rating) => { sent.push(r); return ok ? Promise.resolve() : Promise.reject(new Error('not signed in')) }
    const p = rate('a', 'like', send)
    expect(knownRating('a')).toBe('like') // before the server answered
    expect(await p).toBe('')
    ok = false
    const q = rate('a', 'like', send)
    expect(knownRating('a')).toBe('none')
    expect(await q).toBe('not signed in')
    expect(knownRating('a')).toBe('like')
    expect(sent).toEqual(['like', 'none'])
  })
})
