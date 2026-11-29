import { describe, expect, it } from 'vitest'
import type { Card, Shelf } from '../api'
import { artistTabs } from './artistTabs'

const card = (kind: Card['kind'], id: string): Card => ({ kind, id, title: id, subtitle: '', thumb: '' })
const shelf = (title: string, items: Card[], kind?: string): Shelf => ({ title, items, kind })

describe('artistTabs', () => {
  it('uses tagged shelves and top songs in order', () => {
    const t = artistTabs([
      shelf('Fans also like', [card('artist', 'a')], 'similar'),
      shelf('Singles', [card('album', 's')], 'singles'),
      shelf('Albums', [card('album', 'x')], 'albums'),
      shelf('Videos', [card('video', 'v')]),
    ], 5)
    expect(t.map((x) => x.id)).toEqual(['albums', 'singles', 'songs', 'similar'])
  })
  it('falls back by title and by artist items, drops the rest', () => {
    const t = artistTabs([
      shelf('Albums', [card('album', 'x')]),
      shelf('Singles & EPs', [card('album', 's')]),
      shelf('Fans might also like', [card('artist', 'a'), card('artist', 'b')]),
      shelf('Featured on', [card('playlist', 'p')]),
    ], 0)
    expect(t.map((x) => x.id)).toEqual(['albums', 'singles', 'similar'])
  })
  it('is empty when there is nothing', () => {
    expect(artistTabs([shelf('Videos', [card('video', 'v')])], 0)).toEqual([])
  })
})
