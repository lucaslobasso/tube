import { describe, expect, it } from 'vitest'
import { FOOT, barOrder, navItems, tabOf } from './tabs'

describe('navItems', () => {
  it('lists Search first, then Home, Library and Playing; Settings is the footer', () => {
    expect(navItems(true, false).map((i) => i.id)).toEqual(['search', 'home', 'library', 'now'])
    expect(FOOT.map((i) => i.id)).toEqual(['settings'])
  })

  it('drops Library while signed out', () => {
    expect(navItems(false, false).map((i) => i.id)).toEqual(['search', 'home', 'now'])
  })

  it('puts a dot on Playing while music plays', () => {
    expect(navItems(true, true).filter((i) => i.id === 'now')[0].badge).toBe(true)
    expect(navItems(true, false).filter((i) => i.id === 'now')[0].badge).toBe(undefined)
  })
})

describe('barOrder', () => {
  it('puts Search in the middle slot of the phone bar', () => {
    expect(barOrder(navItems(true, false))).toEqual(['home', 'library', 'search', 'now', 'settings'])
    expect(barOrder(navItems(false, false))).toEqual(['home', 'now', 'search', 'settings'])
  })
})

describe('tabOf', () => {
  it('lights the section (entry 1), else Home', () => {
    expect(tabOf([{ route: { name: 'home' } }])).toBe('home')
    expect(tabOf([{ route: { name: 'home' } }, { route: { name: 'search' } }, { route: { name: 'album' } }])).toBe('search')
    expect(tabOf([{ route: { name: 'home' } }, { route: { name: 'settings' } }])).toBe('settings')
    expect(tabOf([{ route: { name: 'home' } }, { route: { name: 'album' } }])).toBe('home')
  })
})
