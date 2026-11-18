// Wraps the TV icon (client/shells/tizen/icon.png, 512x512) into tunebox.ico for the Windows app.
// Windows Vista and later read PNG-compressed icon entries; one 256x256 entry is scaled for the tray.
// Usage: node windows/make-ico.mjs   (after node client/shells/tizen/make-icon.mjs)
import { readFileSync, writeFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { inflateSync, deflateSync } from 'node:zlib'

const here = dirname(fileURLToPath(import.meta.url))
const src = readFileSync(join(here, '..', 'client', 'shells', 'tizen', 'icon.png'))

// Decode the 512px RGBA PNG written by make-icon.mjs (filter type 0 on every row) and halve it.
function chunks(buf) {
  const out = {}
  let off = 8
  while (off < buf.length) {
    const len = buf.readUInt32BE(off)
    const type = buf.toString('ascii', off + 4, off + 8)
    const data = buf.subarray(off + 8, off + 8 + len)
    out[type] = out[type] ? Buffer.concat([out[type], data]) : data
    off += 12 + len
  }
  return out
}
const c = chunks(src)
const w = c.IHDR.readUInt32BE(0)
const raw = inflateSync(c.IDAT)
const half = w / 2
const small = Buffer.alloc(half * (half * 4 + 1))
for (let y = 0; y < half; y++) {
  small[y * (half * 4 + 1)] = 0
  for (let x = 0; x < half; x++) {
    for (let k = 0; k < 4; k++) {
      let sum = 0
      for (let dy = 0; dy < 2; dy++)
        for (let dx = 0; dx < 2; dx++) sum += raw[(y * 2 + dy) * (w * 4 + 1) + 1 + (x * 2 + dx) * 4 + k]
      small[y * (half * 4 + 1) + 1 + x * 4 + k] = Math.round(sum / 4)
    }
  }
}

const crcTable = new Uint32Array(256)
for (let n = 0; n < 256; n++) {
  let v = n
  for (let k = 0; k < 8; k++) v = v & 1 ? 0xedb88320 ^ (v >>> 1) : v >>> 1
  crcTable[n] = v >>> 0
}
const crc32 = (buf) => {
  let v = 0xffffffff
  for (const b of buf) v = crcTable[(v ^ b) & 0xff] ^ (v >>> 8)
  return (v ^ 0xffffffff) >>> 0
}
const chunk = (type, data) => {
  const len = Buffer.alloc(4)
  len.writeUInt32BE(data.length)
  const td = Buffer.concat([Buffer.from(type, 'ascii'), data])
  const crc = Buffer.alloc(4)
  crc.writeUInt32BE(crc32(td))
  return Buffer.concat([len, td, crc])
}
const ihdr = Buffer.from(c.IHDR)
ihdr.writeUInt32BE(half, 0)
ihdr.writeUInt32BE(half, 4)
const png = Buffer.concat([src.subarray(0, 8), chunk('IHDR', ihdr), chunk('IDAT', deflateSync(small, { level: 9 })), chunk('IEND', Buffer.alloc(0))])

// ICONDIR + one ICONDIRENTRY + the PNG.
const head = Buffer.alloc(6 + 16)
head.writeUInt16LE(0, 0) // reserved
head.writeUInt16LE(1, 2) // type: icon
head.writeUInt16LE(1, 4) // count
head[6] = 0 // width 256
head[7] = 0 // height 256
head[8] = 0 // palette
head[9] = 0
head.writeUInt16LE(1, 10) // planes
head.writeUInt16LE(32, 12) // bpp
head.writeUInt32LE(png.length, 14)
head.writeUInt32LE(22, 18) // offset
const out = join(here, 'Tunebox.Windows', 'tunebox.ico')
writeFileSync(out, Buffer.concat([head, png]))
console.log(`Wrote ${out} (${head.length + png.length} bytes)`)
