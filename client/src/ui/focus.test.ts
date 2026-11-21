import { describe, expect, it } from 'vitest'
import { pickNext } from './focus'
import type { Box } from './focus'

function box(left: number, top: number, w = 100, h = 100): Box {
  return { left, top, right: left + w, bottom: top + h }
}

// 3x3 grid, 100x100 boxes with 20px gaps. Index = row * 3 + column.
const grid: Box[] = []
for (let r = 0; r < 3; r++) for (let c = 0; c < 3; c++) grid.push(box(c * 120, r * 120))

describe('pickNext in a 3x3 grid', () => {
  it('moves one step in each direction from the centre', () => {
    expect(pickNext(grid[4], grid, 'right')).toBe(5)
    expect(pickNext(grid[4], grid, 'left')).toBe(3)
    expect(pickNext(grid[4], grid, 'up')).toBe(1)
    expect(pickNext(grid[4], grid, 'down')).toBe(7)
  })

  it('returns -1 at the edges', () => {
    expect(pickNext(grid[2], grid, 'right')).toBe(-1)
    expect(pickNext(grid[0], grid, 'left')).toBe(-1)
    expect(pickNext(grid[1], grid, 'up')).toBe(-1)
    expect(pickNext(grid[7], grid, 'down')).toBe(-1)
  })

  it('never jumps to another row sideways', () => {
    // Only boxes in other rows lie to the right.
    const others = [grid[3], grid[4], grid[5], grid[6]]
    expect(pickNext(grid[2], others, 'right')).toBe(-1)
    expect(pickNext(grid[0], others, 'left')).toBe(-1)
  })

  it('goes to the neighbour in the same row, not a diagonal one', () => {
    expect(pickNext(grid[2], grid, 'left')).toBe(1)
    expect(pickNext(grid[3], grid, 'right')).toBe(4)
  })

  it('does not select the box itself', () => {
    expect(pickNext(grid[4], [grid[4]], 'right')).toBe(-1)
  })

  it('returns -1 for no candidates', () => {
    expect(pickNext(grid[4], [], 'down')).toBe(-1)
  })
})

describe('pickNext vertical choices', () => {
  const nextRow = [box(0, 120), box(120, 120), box(240, 120)]

  it('from a short row picks the horizontally nearest box below', () => {
    expect(pickNext(box(260, 0), nextRow, 'down')).toBe(2)
    expect(pickNext(box(0, 0, 60, 100), nextRow, 'down')).toBe(0)
  })

  it('picks the closer of two boxes when between columns', () => {
    // Spans 170..270: overlaps the 2nd and 3rd columns, closer to the 2nd's left edge.
    expect(pickNext(box(170, 0), nextRow, 'down')).toBe(1)
  })

  it('the nearest row wins over a farther, better aligned box', () => {
    const boxes = [box(0, 300), box(60, 120)]
    expect(pickNext(box(0, 0), boxes, 'down')).toBe(1)
  })

  it('moves up to the nearest row above', () => {
    const boxes = [box(0, 0), box(0, 120)]
    expect(pickNext(box(0, 240), boxes, 'up')).toBe(1)
  })
})

// ---- shell nav (transit-ui focus-shell) on Station's single app scope ----------------------

/** Just enough DOM for focus.ts: attribute selectors only, boxes given by hand. */
class FakeEl {
  attrs: { [k: string]: string } = {}
  children: FakeEl[] = []
  parentElement: FakeEl | null = null
  isConnected = true
  scrollTop = 0
  clientHeight = 0
  scrollHeight = 0
  constructor(public box: Box, attrs: { [k: string]: string } = {}) {
    this.attrs = attrs
  }
  add(...kids: FakeEl[]): this {
    for (const k of kids) {
      k.parentElement = this
      this.children.push(k)
    }
    return this
  }
  hasAttribute(n: string) { return Object.prototype.hasOwnProperty.call(this.attrs, n) }
  getAttribute(n: string) { return this.hasAttribute(n) ? this.attrs[n] : null }
  get offsetWidth() { return this.box.right - this.box.left }
  get offsetHeight() { return this.box.bottom - this.box.top }
  getBoundingClientRect() { return this.box }
  contains(o: FakeEl | null): boolean {
    for (let n = o; n; n = n.parentElement) if (n === this) return true
    return false
  }
  private matches(sel: string) { return this.hasAttribute(sel.replace(/^\[|\]$/g, '')) }
  closest(sel: string): FakeEl | null {
    for (let n: FakeEl | null = this; n; n = n.parentElement) if (n.matches(sel)) return n
    return null
  }
  querySelectorAll(sel: string): FakeEl[] {
    const out: FakeEl[] = []
    const walk = (e: FakeEl) => { for (const c of e.children) { if (c.matches(sel)) out.push(c); walk(c) } }
    walk(this)
    return out
  }
  querySelector(sel: string) { return this.querySelectorAll(sel)[0] || null }
  focus() { (globalThis as unknown as { document: { activeElement: unknown } }).document.activeElement = this }
}

function shellPage() {
  const item = (top: number, id: string, current = false) =>
    new FakeEl(box(0, top, 80, 64), current ? { 'data-f': '', 'data-fk': 'nav-' + id, 'aria-current': 'page' } : { 'data-f': '', 'data-fk': 'nav-' + id })
  const home = item(80, 'home')
  const search = item(150, 'search', true)
  const settings = item(700, 'settings')
  const nav = new FakeEl(box(0, 0, 80, 800), { 'data-f-shell': '', 'data-f-group': 'nav' }).add(home, search, settings)
  const tiles = [new FakeEl(box(100, 500), { 'data-f': '' }), new FakeEl(box(220, 500), { 'data-f': '' })]
  const above = new FakeEl(box(100, 300), { 'data-f': '' })
  const screen = new FakeEl(box(80, 0, 1000, 800)).add(above, ...tiles)
  const root = new FakeEl(box(0, 0, 1080, 800), { 'data-f-base': '' }).add(nav, screen)
  const doc = { activeElement: null as unknown, body: {}, querySelectorAll: (s: string) => root.querySelectorAll(s) }
  ;(globalThis as unknown as { document: unknown }).document = doc
  return { root, nav, home, search, settings, tiles, above }
}

describe('shell nav focus (Station single scope)', () => {
  it('Left from the first column enters the rail on the current tab, Right returns', async () => {
    const { pushScope, popScope, focusEl, move, focused } = await import('./focus')
    const p = shellPage()
    pushScope(p.root as unknown as HTMLElement)
    try {
      focusEl(p.tiles[0] as unknown as HTMLElement)
      expect(move('left')).toBe(true)
      // The current tab, although the tile is not level with it.
      expect(focused()).toBe(p.search)
      expect(move('down')).toBe(true)
      expect(focused()).toBe(p.settings)
      // The last item: nothing below on the rail, and the content is not entered sideways.
      expect(move('down')).toBe(false)
      expect(focused()).toBe(p.settings)
      expect(move('right')).toBe(true)
      expect(focused()).toBe(p.tiles[0])
    } finally {
      popScope(p.root as unknown as HTMLElement)
    }
  })

  it('Up and Down in the content never slide into the rail', async () => {
    const { pushScope, popScope, focusEl, move, focused } = await import('./focus')
    const p = shellPage()
    pushScope(p.root as unknown as HTMLElement)
    try {
      focusEl(p.tiles[0] as unknown as HTMLElement)
      expect(move('up')).toBe(true)
      expect(focused()).toBe(p.above)
      expect(move('up')).toBe(false)
      expect(focused()).toBe(p.above)
    } finally {
      popScope(p.root as unknown as HTMLElement)
    }
  })
})

// ---- phone layout: content above, mini player bar, tab bar at the bottom ---------------------

function phonePage(atEnd: boolean) {
  const tab = (left: number, id: string, current = false) =>
    new FakeEl(box(left, 740, 90, 60), current ? { 'data-f': '', 'aria-current': 'page', 'data-fk': id } : { 'data-f': '', 'data-fk': id })
  const home = tab(0, 'home')
  const search = tab(100, 'search', true)
  const nav = new FakeEl(box(0, 740, 400, 60), { 'data-f-shell': '', 'data-f-group': 'nav' }).add(home, search)
  const play = new FakeEl(box(10, 660, 60, 60), { 'data-f': '' })
  const bar = new FakeEl(box(0, 650, 400, 80)).add(play)
  const rows = [new FakeEl(box(10, 500, 380, 60), { 'data-f': '' }), new FakeEl(box(10, 570, 380, 60), { 'data-f': '' })]
  // A row clipped below the visible area of the screen (stage ends at 650).
  const clipped = new FakeEl(box(10, 655, 380, 60), { 'data-f': '' })
  const screen = new FakeEl(box(0, 0, 400, 650), { 'data-vscroll': '' }).add(...rows, clipped)
  screen.clientHeight = 650
  screen.scrollHeight = 900
  screen.scrollTop = atEnd ? 250 : 0
  const root = new FakeEl(box(0, 0, 400, 800), { 'data-f-base': '' }).add(screen, bar, nav)
  const doc = { activeElement: null as unknown, body: {}, querySelectorAll: (q: string) => root.querySelectorAll(q) }
  ;(globalThis as unknown as { document: unknown }).document = doc
  return { root, play, home, search, rows, clipped }
}

describe('phone bottom bar: Down from content', () => {
  it('at the end of the screen, Down skips clipped rows for the mini player, then the tab bar', async () => {
    const { pushScope, popScope, focusEl, move, focused } = await import('./focus')
    const p = phonePage(true)
    pushScope(p.root as unknown as HTMLElement)
    try {
      focusEl(p.rows[1] as unknown as HTMLElement)
      expect(move('down')).toBe(true)
      expect(focused()).toBe(p.play)
      expect(move('down')).toBe(true)
      expect(focused()).toBe(p.search) // the current tab
    } finally {
      popScope(p.root as unknown as HTMLElement)
    }
  })

  it('before the end, Down still walks to the next row', async () => {
    const { pushScope, popScope, focusEl, move, focused } = await import('./focus')
    const p = phonePage(false)
    pushScope(p.root as unknown as HTMLElement)
    try {
      focusEl(p.rows[1] as unknown as HTMLElement)
      expect(move('down')).toBe(true)
      expect(focused()).toBe(p.clipped)
    } finally {
      popScope(p.root as unknown as HTMLElement)
    }
  })
})
