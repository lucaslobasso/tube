import type { Card, Shelf } from '../api'

export type ArtistTabId = 'albums' | 'singles' | 'songs' | 'similar'

export const ARTIST_TAB_LABELS: Record<ArtistTabId, string> = {
  albums: 'Albums',
  singles: 'Singles & EPs',
  songs: 'Top songs',
  similar: 'Similar',
}

function find(shelves: Shelf[], kind: string, title: RegExp | null, all?: (c: Card) => boolean): Shelf | undefined {
  for (let i = 0; i < shelves.length; i++) if (shelves[i].kind === kind && shelves[i].items.length) return shelves[i]
  for (let i = 0; i < shelves.length; i++) {
    const sh = shelves[i]
    if (sh.kind || !sh.items.length) continue
    if (title && title.test(sh.title)) return sh
    if (all && sh.items.every(all)) return sh
  }
  return undefined
}

export function albumsShelf(shelves: Shelf[]): Shelf | undefined {
  return find(shelves, 'albums', /album/i)
}

/** The tabs of an artist page, in order, with only the ones that have content. Untagged playlists / videos shelves are dropped. */
export function artistTabs(shelves: Shelf[], songCount: number): { id: ArtistTabId; items?: Card[] }[] {
  const out: { id: ArtistTabId; items?: Card[] }[] = []
  const albums = albumsShelf(shelves)
  if (albums) out.push({ id: 'albums', items: albums.items })
  const singles = find(shelves, 'singles', /single|\bep\b/i)
  if (singles && singles !== albums) out.push({ id: 'singles', items: singles.items })
  if (songCount) out.push({ id: 'songs' })
  const similar = find(shelves, 'similar', null, (c) => c.kind === 'artist')
  if (similar) out.push({ id: 'similar', items: similar.items })
  return out
}
