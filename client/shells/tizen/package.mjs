// Packages dist-tizen/app into a signed dist-tizen/Station.wgt and optionally installs/runs it on a TV.
// Usage: node shells/tizen/package.mjs [--profile <name>] [--install <tv-ip>] [--run]
// The signing profile can also come from the TIZEN_PROFILE env var.
import { spawnSync } from 'node:child_process'
import { existsSync, mkdirSync, readdirSync, renameSync, rmSync } from 'node:fs'
import { homedir } from 'node:os'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..')
const distDir = join(root, 'dist-tizen')
const appDir = join(distDir, 'app')
const pkgDir = join(distDir, 'pkg')
const wgtPath = join(distDir, 'Station.wgt')
const APP_ID = 'StationTv1.Station'
const isWin = process.platform === 'win32'

function die(msg) {
  console.error(`\npackage: ${msg}`)
  process.exit(1)
}

// ---- Arguments --------------------------------------------------------------------------
const args = process.argv.slice(2)
let profile = process.env.TIZEN_PROFILE || ''
let installHost = ''
let run = false
for (let i = 0; i < args.length; i++) {
  const a = args[i]
  if (a === '--profile') profile = args[++i] || ''
  else if (a === '--install') installHost = args[++i] || ''
  else if (a === '--run') run = true
  else die(`unknown argument "${a}". Usage: --profile <name> [--install <tv-ip>] [--run]`)
}
if (run && !installHost) die('--run needs --install <tv-ip> (the app is run on the TV it was installed to).')
if (installHost && !/^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?(:\d{1,5})?$/.test(installHost)) {
  die(`"${installHost}" does not look like an IP address or hostname (optionally with :port).`)
}
if (!profile) {
  die(
    'no signing profile given. Pass --profile <name> or set TIZEN_PROFILE.\n' +
      'Create one in Tizen Studio: Tools > Certificate Manager (a Samsung certificate that lists your TV\'s DUID).\n' +
      'Profile names are listed in Certificate Manager.',
  )
}
if (!/^[\w .-]+$/.test(profile)) die(`profile name "${profile}" has unexpected characters.`)

// ---- Locate tools -----------------------------------------------------------------------
const exe = (name) => (isWin ? `${name}.exe` : name)
const bat = (name) => (isWin ? `${name}.bat` : name)

function onPath(name) {
  const r = spawnSync(isWin ? 'where' : 'which', [name], { encoding: 'utf8' })
  if (r.status !== 0) return null
  // `where` may list several matches; prefer the first.
  return r.stdout.split(/\r?\n/).find(Boolean) || null
}

function studioRoots() {
  const roots = []
  if (process.env.TIZEN_STUDIO) roots.push(process.env.TIZEN_STUDIO)
  if (isWin) roots.push('C:\\tizen-studio')
  roots.push(join(homedir(), 'tizen-studio'))
  return roots
}

function findTizen() {
  const p = onPath(bat('tizen')) || onPath('tizen')
  if (p) return p
  for (const r of studioRoots()) {
    const c = join(r, 'tools', 'ide', 'bin', bat('tizen'))
    if (existsSync(c)) return c
  }
  return null
}

function findSdb(tizenPath) {
  const p = onPath(exe('sdb')) || onPath('sdb')
  if (p) return p
  const candidates = studioRoots().map((r) => join(r, 'tools', exe('sdb')))
  // <studio>/tools/ide/bin/tizen(.bat) -> <studio>/tools/sdb(.exe)
  candidates.push(join(dirname(tizenPath), '..', '..', exe('sdb')))
  return candidates.find((c) => existsSync(c)) || null
}

const tizen = findTizen()
if (!tizen) {
  die(
    'Tizen CLI not found.\n' +
      '  1. Install Tizen Studio (https://developer.samsung.com/smarttv/develop/getting-started/setting-up-sdk/installing-tv-sdk.html).\n' +
      '     In the Package Manager add "TV Extensions" and "Samsung Certificate Extension".\n' +
      '  2. In Certificate Manager create a Samsung certificate profile that includes your TV\'s DUID.\n' +
      '  3. Make "tizen" reachable: add <tizen-studio>\\tools\\ide\\bin to PATH, or set TIZEN_STUDIO to the install folder\n' +
      '     (looked in %TIZEN_STUDIO%, C:\\tizen-studio, ~/tizen-studio).',
  )
}

// ---- Process helpers --------------------------------------------------------------------
// .bat files can only be started through cmd.exe. With shell:true Node joins the arguments into
// one string, so quote each one and reject characters cmd would still interpret inside quotes.
const needsShell = (cmd) => isWin && /\.(bat|cmd)$/i.test(cmd)
function checkArgs(list) {
  for (const a of list) {
    if (/["%^&|<>!\r\n]/.test(a)) die(`refusing argument with shell-special characters: ${a}`)
  }
}

function exec(cmd, list, opts = {}) {
  const shell = needsShell(cmd)
  let file = cmd
  let argv = list
  if (shell) {
    checkArgs([cmd, ...list])
    file = `"${cmd}"`
    argv = list.map((a) => `"${a}"`)
  }
  console.log(`> ${cmd} ${list.join(' ')}`)
  const r = spawnSync(file, argv, { shell, cwd: root, windowsHide: true, ...opts })
  if (r.error) die(`could not start ${cmd}: ${r.error.message}`)
  return r
}

function mustRun(cmd, list, what) {
  const r = exec(cmd, list, { stdio: 'inherit' })
  if (r.status !== 0) die(`${what} failed (exit code ${r.status}).`)
}

// ---- Package ----------------------------------------------------------------------------
if (!existsSync(join(appDir, 'config.xml'))) {
  die(`${appDir} is missing or incomplete. Run "npm run build:tizen" first.`)
}
rmSync(pkgDir, { recursive: true, force: true })
mkdirSync(pkgDir, { recursive: true })
mustRun(tizen, ['package', '-t', 'wgt', '-s', profile, '-o', pkgDir, '--', appDir], 'tizen package')

const wgts = readdirSync(pkgDir).filter((f) => f.toLowerCase().endsWith('.wgt'))
if (wgts.length !== 1) die(`expected one .wgt in ${pkgDir}, found ${wgts.length}.`)
rmSync(wgtPath, { force: true })
renameSync(join(pkgDir, wgts[0]), wgtPath)
rmSync(pkgDir, { recursive: true, force: true })
console.log(`Packaged ${wgtPath}`)

if (!installHost) process.exit(0)

// ---- Install / run ----------------------------------------------------------------------
const sdb = findSdb(tizen)
if (!sdb) die('sdb not found next to Tizen Studio. Add <tizen-studio>\\tools to PATH or set TIZEN_STUDIO.')

// sdb connects on port 26101 by default.
mustRun(sdb, ['connect', installHost], 'sdb connect')

const dev = exec(sdb, ['devices'], { encoding: 'utf8' })
if (dev.status !== 0) die('sdb devices failed.')
// Lines look like: "192.168.1.50:26101\tdevice\tUE55XXXX". Skip the header line.
const rows = dev.stdout
  .split(/\r?\n/)
  .slice(1)
  .map((l) => l.trim().split(/\s+/))
  .filter((c) => c.length >= 2)
const hostOnly = installHost.replace(/:\d+$/, '')
const match = rows.find((c) => c[0] === installHost || c[0].startsWith(`${hostOnly}:`))
if (!match) {
  die(`${installHost} is not listed by "sdb devices". Is Developer Mode on, with this PC's IP set on the TV?\n${dev.stdout}`)
}
if (match[1] !== 'device') {
  die(`device ${match[0]} is in state "${match[1]}" (expected "device"). Check that the TV accepted the connection.`)
}
const target = match[0]

mustRun(tizen, ['install', '-n', 'Station.wgt', '-t', target, '--', distDir], 'tizen install')
if (run) mustRun(tizen, ['run', '-p', APP_ID, '-t', target], 'tizen run')
console.log('Done.')
