// Shell tabs: the nav items and which one a route stack lights. Pure, so the rules are
// unit-tested (tabs.test.ts); app.tsx wires them to <Nav>.

import type { NavItem } from './transit/src/Nav'
import { centerOrder } from './transit/src/nav-order'

const SEARCH: NavItem = { id: 'search', label: 'Search', icon: 'search' }
const HOME: NavItem = { id: 'home', label: 'Home', icon: 'home' }
/** Shown while the server is signed in to YouTube Music. */
const LIBRARY: NavItem = { id: 'library', label: 'Library', icon: 'library' }
const NOW: NavItem = { id: 'now', label: 'Playing', icon: 'queue' }

/** Pinned to the bottom of the rail (directly above the clock + status); last on the bar. */
export const FOOT: NavItem[] = [{ id: 'settings', label: 'Settings', icon: 'settings' }]

/**
 * The nav, top to bottom: Search, Home, Library (signed in only), Playing (a dot while playing),
 * then Settings in the footer. No now-playing mini or account item: the player bar shows the
 * track, and the account is in Settings.
 */
export function navItems(signedIn: boolean, playing: boolean): NavItem[] {
  const now: NavItem = playing ? { id: NOW.id, label: NOW.label, icon: NOW.icon, badge: true } : NOW
  return signedIn ? [SEARCH, HOME, LIBRARY, now] : [SEARCH, HOME, now]
}

/** The phone bar's order: Home, Library, Search, Playing, Settings (Search in the middle). */
export function barOrder(items: NavItem[]): string[] {
  return centerOrder(items.concat(FOOT).map((i) => i.id), 'search')
}

/**
 * The tab a stack belongs to. tab() keeps [home, section], so the section is entry 1; pages
 * opened from a section (album, artist) keep that section lit.
 */
export function tabOf(stack: { route: { name: string } }[]): string {
  const r = (stack[1] || stack[0]).route
  return r.name === 'search' || r.name === 'library' || r.name === 'now' || r.name === 'settings' ? r.name : 'home'
}
