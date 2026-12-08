// Regenerates docs/screenshots/*.png from a running, signed-in Tube server.
//   npm i --no-save playwright-core          (in any folder that can resolve it)
//   TUBE_URL=http://localhost:7336 [TRANSIT_DEVICE_KEY=...] [BROWSER=path/to/chrome-or-edge] node docs/capture.mjs <outDir>
// Raw PNGs go to <outDir>. Check them for personal data (account name, playlist owners) before
// committing (playlist owner names, the account name in Settings). Playlist and Settings
// pictures were taken the same way by hand: open the page, replace the name, screenshot.
// The pictures in docs/screenshots were also palette-reduced (128 colours) to keep them small.
import { chromium } from 'playwright-core'
import fs from 'node:fs'

const url = process.env.TUBE_URL || 'http://localhost:7336'
const key = process.env.TRANSIT_DEVICE_KEY
const exe = process.env.BROWSER || 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe'
const out = process.argv[2] || 'shots'
fs.mkdirSync(out, { recursive: true })

const browser = await chromium.launch({ executablePath: exe, headless: true, args: ['--mute-audio', '--autoplay-policy=no-user-gesture-required'] })

async function run(W, H, prefix, tv) {
  const ctx = await browser.newContext({ viewport: { width: W, height: H }, extraHTTPHeaders: key ? { 'X-Transit-Device': key } : {} })
  const p = await ctx.newPage()
  await p.goto(url, { waitUntil: 'networkidle' })
  await p.waitForTimeout(2000)
  if (tv) await p.evaluate(() => document.documentElement.classList.add('tv'))
  const settle = async (ms = 1500) => { await p.mouse.move(W - 10, 5); await p.evaluate(() => document.activeElement && document.activeElement.blur()); await p.waitForTimeout(ms) }
  const nav = async t => { await p.locator(`button[title="${t}"]`).click(); await settle(1200) }
  const shot = async n => { await settle(600); await p.screenshot({ path: `${out}/${prefix}${n}.png` }) }
  const card = async txt => { await p.locator('.screen:not(.screen-hidden) .card', { hasText: txt }).first().click(); await settle(3500) }
  const play = async (q, song) => { await nav('Search'); await p.locator('.search-head input').fill(q); await p.keyboard.press('Enter'); await settle(4000); await p.locator('.screen:not(.screen-hidden) [data-f]', { hasText: song }).first().click(); await settle(5000) }
  await play('Nujabes', 'Letter from Yokosuka'); await shot('search')
  await card('Metaphorical Music'); await shot('album')
  await nav('Search'); await card('Nujabes'); await shot('artist')
  await nav('Home'); await shot('home')
  await nav('Library'); await shot('library')
  await play('The Killers Mr. Brightside', 'Mr. Brightside')
  await nav('Playing'); await shot('now-playing')
  await ctx.close()
}
await run(1440, 900, '', false)
await run(1920, 1080, 'tv-', true)
await browser.close()
