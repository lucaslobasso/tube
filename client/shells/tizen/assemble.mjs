// Run after `vite build --config vite.tizen.config.ts`.
// Builds a clean dist-tizen/app/ (the folder `tizen package` signs) and checks the bundle
// for APIs that do not exist in Chromium 63 (Tizen 5.0).
import { cpSync, existsSync, mkdirSync, readdirSync, readFileSync, rmSync, statSync, writeFileSync } from 'node:fs'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const here = dirname(fileURLToPath(import.meta.url))
const root = resolve(here, '..', '..') // client/
const buildDir = join(root, 'dist-tizen', 'build')
const appDir = join(root, 'dist-tizen', 'app')

// ---- Pattern lists: extend here ---------------------------------------------------------
const JS_FORBIDDEN = [
  '.flatMap(',
  '.flat()',
  'Object.fromEntries',
  '.replaceAll(',
  '.matchAll(',
  '.trimStart(',
  '.trimEnd(',
  'Promise.allSettled',
  'globalThis',
  'queueMicrotask',
  'AbortController',
  'ResizeObserver',
  '.replaceChildren(',
  'structuredClone',
  'import(', // dynamic import must not survive in the single-file bundle
]
const CSS_FORBIDDEN = [
  'aspect-ratio',
  'inset:',
  'clamp(',
  ':focus-visible',
  ':is(',
  ':where(',
  ':has(',
  'backdrop-filter',
]
// `gap:` is fine in grid (grid-gap, or gap on a grid container) but not in flexbox on Chromium 63.
const CSS_WARN_GAP = /(^|[^-\w])gap\s*:/g
// -----------------------------------------------------------------------------------------

const CONTEXT = 40

function fail(msg) {
  console.error(`\nassemble: ${msg}`)
  process.exit(1)
}

function snippet(text, start, len) {
  const from = Math.max(0, start - CONTEXT)
  const to = Math.min(text.length, start + len + CONTEXT)
  return text.slice(from, to).replace(/\s+/g, ' ')
}

function findAll(text, needle) {
  const hits = []
  let i = text.indexOf(needle)
  while (i !== -1) {
    hits.push(i)
    i = text.indexOf(needle, i + needle.length)
  }
  return hits
}

/** Returns { errors: string[], warnings: string[] } for one file's text. */
export function compatGuard(file, text, forbidden, gapRegex) {
  const errors = []
  const warnings = []
  for (const pat of forbidden) {
    for (const off of findAll(text, pat)) {
      errors.push(`${file} @${off}: "${pat}"  ...${snippet(text, off, pat.length)}...`)
    }
  }
  if (gapRegex) {
    for (const m of text.matchAll(gapRegex)) {
      const off = m.index + m[1].length
      warnings.push(
        `${file} @${off}: gap declaration - verify it is inside a grid container (flex gap is missing in Chromium 63)  ...${snippet(text, off, 4)}...`,
      )
    }
  }
  return { errors, warnings }
}

const jsSrc = join(buildDir, 'app.js')
const cssSrc = join(buildDir, 'app.css')
if (!existsSync(jsSrc)) {
  fail(`bundle not found: ${jsSrc}\nRun "npm run build:tizen" (the Vite build must run first).`)
}
if (!existsSync(cssSrc)) {
  fail(
    `stylesheet not found: ${cssSrc}\nVite emitted no CSS (check build.lib.cssFileName in vite.tizen.config.ts). index.html links app.css, so this is an error.`,
  )
}

rmSync(appDir, { recursive: true, force: true })
mkdirSync(appDir, { recursive: true })
for (const f of ['config.xml', 'index.html', 'icon.png']) {
  const src = join(here, f)
  if (!existsSync(src)) fail(`missing shell file: ${src}`)
  cpSync(src, join(appDir, f))
}

// One version source: package.json. The packaged config.xml always carries its version.
const version = JSON.parse(readFileSync(join(root, 'package.json'), 'utf8')).version
const configPath = join(appDir, 'config.xml')
const config = readFileSync(configPath, 'utf8')
const versioned = config.replace(/(<widget\s[^>]*?\sversion=")[^"]*(")/, `$1${version}$2`)
if (versioned === config && !config.includes(`version="${version}"`)) fail('config.xml: no version attribute on <widget>')
writeFileSync(configPath, versioned)

cpSync(jsSrc, join(appDir, 'app.js'))

// Fonts. Vite's library mode inlines every url() asset as base64, so the transit-ui Fira Code
// faces (woff2 + woff, 4 weights) would bloat app.css to ~500 KB, all parsed up front. Write each
// one out as a file under fonts/ (named after the vendored source when the bytes match) and point
// url() at it, relative to app.css: the engine then fetches only the woff2 it uses.
const fontSrcDir = join(root, 'src', 'ui', 'transit', 'fonts')
const known = new Map()
if (existsSync(fontSrcDir)) {
  for (const f of readdirSync(fontSrcDir)) if (/\.(woff2?|ttf|otf)$/.test(f)) known.set(readFileSync(join(fontSrcDir, f)).toString('base64'), f)
}
let fontCount = 0
const cssText = readFileSync(cssSrc, 'utf8').replace(
  /url\(\s*["']?data:(?:font\/|application\/(?:font-|x-font-)?)(woff2|woff|ttf|otf|truetype|opentype)[^;,]*;base64,([A-Za-z0-9+/=]+)["']?\s*\)/g,
  (_, kind, b64) => {
    const ext = kind === 'truetype' ? 'ttf' : kind === 'opentype' ? 'otf' : kind
    const name = known.get(b64) || `font-${fontCount}.${ext}`
    mkdirSync(join(appDir, 'fonts'), { recursive: true })
    writeFileSync(join(appDir, 'fonts', name), Buffer.from(b64, 'base64'))
    fontCount++
    return `url("fonts/${name}")`
  },
)
if (/url\(\s*["']?data:font/.test(cssText)) fail('app.css still has an inlined font after extraction')
// Any other relative url() must resolve inside the app folder.
for (const m of cssText.matchAll(/url\(\s*["']?(?!data:|https?:|#)([^"')]+)["']?\s*\)/g)) {
  if (!existsSync(join(appDir, m[1]))) fail(`app.css references ${m[1]}, which is not in the app folder`)
}
writeFileSync(join(appDir, 'app.css'), cssText)

const js = compatGuard('app.js', readFileSync(jsSrc, 'utf8'), JS_FORBIDDEN, null)
const css = compatGuard('app.css', cssText, CSS_FORBIDDEN, CSS_WARN_GAP)

for (const w of css.warnings) console.warn(`WARNING ${w}`)
const errors = [...js.errors, ...css.errors]
if (errors.length) {
  console.error(`\nCompatibility guard failed (${errors.length} hit${errors.length === 1 ? '' : 's'}); Tizen 5.0 runs Chromium 63:`)
  for (const e of errors) console.error(`  ${e}`)
  process.exit(1)
}

for (const f of ['app.js', 'app.css']) {
  const size = statSync(join(appDir, f)).size
  console.log(`${f}: ${size} bytes (${(size / 1024).toFixed(1)} KB)`)
}
console.log(`fonts: ${fontCount} file(s) in fonts/; config.xml version ${version}`)
console.log(`Assembled ${appDir}`)
