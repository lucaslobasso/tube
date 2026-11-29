import { describe, expect, it } from 'vitest'
import { fromGain, toGain } from './volume'

describe('volume curve', () => {
  it('cubes the slider position', () => {
    expect(toGain(0)).toBe(0)
    expect(toGain(1)).toBe(1)
    expect(toGain(0.5)).toBeCloseTo(0.125, 10)
    expect(toGain(0.39)).toBeCloseTo(0.0593, 3)
  })
  it('round trips every 1% step', () => {
    for (let i = 0; i <= 100; i++) expect(fromGain(toGain(i / 100))).toBe(i / 100)
  })
  it('clamps', () => {
    expect(toGain(-1)).toBe(0)
    expect(toGain(2)).toBe(1)
    expect(fromGain(-1)).toBe(0)
    expect(fromGain(5)).toBe(1)
    expect(fromGain(NaN)).toBe(0)
  })
})
