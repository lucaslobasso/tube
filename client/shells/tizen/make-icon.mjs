// Generates icon.png (512x512) with no dependencies: supersampled shapes -> RGBA -> PNG by hand.
// Usage: node shells/tizen/make-icon.mjs
import { deflateSync } from 'node:zlib'
import { writeFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

const SIZE = 512
const SS = 4 // supersampling per axis
const ACCENT = [0xff, 0x4e, 0x45]
const BG_TOP = [0x1c, 0x1c, 0x1c]
const BG_BOTTOM = [0x0a, 0x0a, 0x0a]

const lerp = (a, b, t) => a + (b - a) * t

// Rounded-square test (corner radius r, inset m).
function inRoundRect(x, y, m, r) {
  const lo = m
  const hi = SIZE - m
  if (x < lo || x > hi || y < lo || y > hi) return false
  const cx = x < lo + r ? lo + r : x > hi - r ? hi - r : x
  const cy = y < lo + r ? lo + r : y > hi - r ? hi - r : y
  return (x - cx) ** 2 + (y - cy) ** 2 <= r * r
}

// A pair of beamed eighth notes: two tilted oval heads, two stems, one slanted beam.
function inHead(x, y, cx, cy) {
  const a = -0.35 // tilt
  const dx = x - cx
  const dy = y - cy
  const u = dx * Math.cos(a) - dy * Math.sin(a)
  const v = dx * Math.sin(a) + dy * Math.cos(a)
  return (u * u) / (58 * 58) + (v * v) / (42 * 42) <= 1
}
function inNote(x, y) {
  if (inHead(x, y, 178, 368) || inHead(x, y, 346, 336)) return true
  if (x >= 212 && x <= 236 && y >= 150 && y <= 362) return true // left stem
  if (x >= 380 && x <= 404 && y >= 118 && y <= 330) return true // right stem
  // Beam from the top of the left stem to the top of the right one, 46px thick.
  if (x >= 212 && x <= 404) {
    const top = 150 + ((118 - 150) * (x - 212)) / (404 - 212)
    if (y >= top && y <= top + 46) return true
  }
  return false
}

const raw = Buffer.alloc(SIZE * (SIZE * 4 + 1))
for (let py = 0; py < SIZE; py++) {
  const rowStart = py * (SIZE * 4 + 1)
  raw[rowStart] = 0 // filter: none
  for (let px = 0; px < SIZE; px++) {
    let bgCov = 0
    let fgCov = 0
    for (let sy = 0; sy < SS; sy++) {
      for (let sx = 0; sx < SS; sx++) {
        const x = px + (sx + 0.5) / SS
        const y = py + (sy + 0.5) / SS
        if (inRoundRect(x, y, 16, 104)) {
          bgCov++
          if (inNote(x, y)) fgCov++
        }
      }
    }
    const n = SS * SS
    const alpha = bgCov / n
    const t = py / (SIZE - 1)
    // Foreground colour over the gradient, weighted by foreground coverage within the shape.
    const f = bgCov ? fgCov / bgCov : 0
    const o = rowStart + 1 + px * 4
    for (let k = 0; k < 3; k++) {
      const bg = lerp(BG_TOP[k], BG_BOTTOM[k], t)
      raw[o + k] = Math.round(lerp(bg, ACCENT[k], f))
    }
    raw[o + 3] = Math.round(alpha * 255)
  }
}

const crcTable = new Uint32Array(256)
for (let n = 0; n < 256; n++) {
  let c = n
  for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1
  crcTable[n] = c >>> 0
}
function crc32(buf) {
  let c = 0xffffffff
  for (const b of buf) c = crcTable[(c ^ b) & 0xff] ^ (c >>> 8)
  return (c ^ 0xffffffff) >>> 0
}
function chunk(type, data) {
  const len = Buffer.alloc(4)
  len.writeUInt32BE(data.length)
  const td = Buffer.concat([Buffer.from(type, 'ascii'), data])
  const crc = Buffer.alloc(4)
  crc.writeUInt32BE(crc32(td))
  return Buffer.concat([len, td, crc])
}

const ihdr = Buffer.alloc(13)
ihdr.writeUInt32BE(SIZE, 0)
ihdr.writeUInt32BE(SIZE, 4)
ihdr[8] = 8 // bit depth
ihdr[9] = 6 // RGBA
// compression, filter, interlace = 0

const png = Buffer.concat([
  Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
  chunk('IHDR', ihdr),
  chunk('IDAT', deflateSync(raw, { level: 9 })),
  chunk('IEND', Buffer.alloc(0)),
])

const out = join(dirname(fileURLToPath(import.meta.url)), 'icon.png')
writeFileSync(out, png)
console.log(`Wrote ${out} (${png.length} bytes)`)
