// Run after `vite build --config vite.tizen.config.ts`.
// Builds a clean dist-tizen/app/ (the folder `tizen package` signs) and checks the bundle
// for APIs that do not exist in Chromium 63 (Tizen 5.0).
import { cpSync, existsSync, mkdirSync, readFileSync, rmSync, statSync } from 'node:fs'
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
cpSync(jsSrc, join(appDir, 'app.js'))
cpSync(cssSrc, join(appDir, 'app.css'))

const js = compatGuard('app.js', readFileSync(jsSrc, 'utf8'), JS_FORBIDDEN, null)
const css = compatGuard('app.css', readFileSync(cssSrc, 'utf8'), CSS_FORBIDDEN, CSS_WARN_GAP)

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
console.log(`Assembled ${appDir}`)
