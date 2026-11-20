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
