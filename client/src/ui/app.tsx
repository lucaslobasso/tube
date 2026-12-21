// App shell: server connection, the screen stack, the shell nav (transit-ui: a rail on wide
// screens and the TV, a bottom bar on phones), the player bar, and the single place where key
// presses arrive.

import { createContext } from 'preact'
import { useContext, useEffect, useMemo, useRef, useState } from 'preact/hooks'
import type { ComponentChildren } from 'preact'
import { Api, isTubeServer, normalizeServer, onReachableChange, serverReachable, setExpiredHandler } from '../api'
import { markExpired, onAccountChange, setAccountFromInfo, takeExpiredToast, useAccount } from '../account'
import { actionFor, isTizen, isWindowsApp, leaveApp, onHostMessage, postToHost, registerRemoteKeys, webviewBridge } from '../platform'
import type { Action } from '../platform'
import { setLow, setLowReporter, useLow } from '../low'
import { Player } from '../player'
import { loadServer, saveServer } from '../store'
import { installKeysMode } from './transit/src/keys-mode'
import { focusEl, focused, keysMode, move, pushScope, setPointerAnchor } from './focus'
import { Button, ErrorText, TextField } from './components'
import { PlayerBar, usePlayerState } from './PlayerBar'
import { Nav as ShellNav } from './transit/src/Nav'
import type { NavStatus } from './transit/src/Nav'
import { FOOT, barOrder, navItems, tabOf } from './tabs'
import { inShell, rememberMainFocus } from './transit/src/focus-shell'
import { usePullRefresh } from './transit/src/use-pull-refresh'
import markSvg from './transit/mark.svg?raw'
import { ArtistScreen } from './screens/Artist'
import { CollectionScreen } from './screens/Collection'
import { LibraryScreen } from './screens/Library'
import { SheetHost, ToastHost, closeSheet, showToast, useSheetOpen } from './overlays'
import { UpdateHost } from './update'
import { configureRemoteLog } from './transit/src/shell/remote-log'
import { deviceKey, markReady, onDeepLink } from './transit/src/shell/shell'
import { deepTarget, playTarget } from '../recent'
import { resetMarks } from '../marks'
import { AuthGate } from './transit/src/auth/gate'
import { MediaTokenHold } from './auth'
import { WindowControls } from './transit/src/WindowControls'
import { Home } from './screens/Home'
import { NowPlaying } from './screens/NowPlaying'
import { Search } from './screens/Search'
import { Settings } from './screens/Settings'

export type Route =
  | { name: 'home' }
  | { name: 'search' }
  | { name: 'library' }
  | { name: 'album'; id: string }
  | { name: 'playlist'; id: string }
  | { name: 'artist'; id: string }
  | { name: 'now' }
  | { name: 'settings' }

interface Entry {
  key: number
  route: Route
}

export interface Nav {
  push(route: Route): void
  /** Switches top-level section: the stack becomes home plus that section. */
  tab(route: Route): void
  /** Pops back to the root of the current section (home, or home plus the section). */
  toSectionRoot(): void
  back(): void
}

export interface AppCtx {
  api: Api
  player: Player
  nav: Nav
  server: string
  setServer(url: string | null): void
}

const Ctx = createContext<AppCtx | null>(null)

export function useApp(): AppCtx {
  const c = useContext(Ctx)
  if (!c) throw new Error('No app context')
  return c
}

// ---- keys ---------------------------------------------------------------------------

type KeyHandler = (action: Action, e: KeyboardEvent) => boolean
const keyHandlers: KeyHandler[] = []

/** Lets a screen see key presses before the defaults. Return true to consume. */
export function useKeys(handler: KeyHandler, active: boolean): void {
  const ref = useRef(handler)
  ref.current = handler
  useEffect(() => {
    if (!active) return
    const h: KeyHandler = (a, e) => ref.current(a, e)
    keyHandlers.push(h)
    return () => {
      const i = keyHandlers.indexOf(h)
      if (i >= 0) keyHandlers.splice(i, 1)
    }
  }, [active])
}

function onKeyDown(e: KeyboardEvent): void {
  const target = e.target as HTMLElement | null
  // Text fields handle their own keys (see TextField).
  if (target && (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA')) return
  const action = actionFor(e)
  if (!action) return
  if (action === 'left' || action === 'right' || action === 'up' || action === 'down') {
    document.documentElement.classList.add('keys')
  }
  for (let i = keyHandlers.length - 1; i >= 0; i--) {
    if (keyHandlers[i](action, e)) {
      e.preventDefault()
      return
    }
  }
  if (action === 'left' || action === 'right' || action === 'up' || action === 'down') {
    move(action)
    e.preventDefault()
  } else if (action === 'enter') {
    const el = focused()
    if (el) el.click()
    e.preventDefault()
  }
}

// ---- screens ------------------------------------------------------------------------

/**
 * One layer of the screen stack. Screens below the top one stay mounted but hidden, so going
 * back is instant and lands on the same item.
 */
export function ScreenFrame(props: { active: boolean; class?: string; fixed?: boolean; onRefresh?: () => Promise<unknown>; children: ComponentChildren }) {
  const ref = useRef<HTMLDivElement>(null)
  const sheetOpen = useSheetOpen()
  // Touch pull-down from the top reloads the screen's data (inert on TV and with a mouse).
  usePullRefresh(ref, () => (props.onRefresh ? props.onRefresh() : undefined), { enabled: !!props.onRefresh && props.active && !props.fixed && !sheetOpen })
  const last = useRef<HTMLElement | null>(null)
  useEffect(() => {
    const el = ref.current
    if (!el) return
    const onFocusIn = (e: FocusEvent) => {
      const t = e.target as HTMLElement
      const holder = t && t.closest ? (t.closest('[data-f]') as HTMLElement | null) : null
      if (holder) {
        last.current = holder
        rememberMainFocus(holder)
      }
    }
    el.addEventListener('focusin', onFocusIn)
    return () => el.removeEventListener('focusin', onFocusIn)
  }, [])
  useEffect(() => {
    const el = ref.current
    if (!props.active || !el) return
    // Wait a frame: the screen has just been unhidden and has no layout yet. With the mouse in
    // use nothing takes focus by itself; a tab switch made on the nav keeps focus there.
    const id = requestAnimationFrame(() => {
      if (!keysMode() || inShell(document.activeElement as HTMLElement | null)) return
      if (last.current && el.contains(last.current) && focusEl(last.current)) return
      focusInside(el)
    })
    return () => cancelAnimationFrame(id)
  }, [props.active])
  return (
    <div
      ref={ref}
      class={'screen ' + (props.fixed ? 'screen-fixed ' : '') + (props.class || '') + (props.active ? '' : ' screen-hidden')}
      data-vscroll={props.fixed ? undefined : ''}
    >
      {props.children}
    </div>
  )
}

/** Focuses the preferred (`data-f-first`) or first focusable element inside `el`. */
export function focusInside(el: HTMLElement): boolean {
  const pick = (el.querySelector('[data-f-first]') || el.querySelector('[data-f]')) as HTMLElement | null
  return focusEl(pick)
}

/** The server's reachability as the nav shows it (api.ts tracks every request). */
function useReachable(): boolean | null {
  const [r, setR] = useState(serverReachable)
  useEffect(() => {
    setR(serverReachable())
    return onReachableChange(setR)
  }, [])
  return r
}

/**
 * The shell nav (Search, Home, Library, Playing, Settings; tabs.ts). Its own component so player
 * updates (the Playing dot) re-render only it. No now-playing mini (the player bar has it) and no
 * account item (Settings > Account).
 */
function AppNav(props: { current: string }) {
  const { nav } = useApp()
  const s = usePlayerState()
  const acct = useAccount()
  const signedIn = acct.state === 'signedIn'
  const online = useReachable()
  const status: NavStatus = {
    online,
    text: online === true ? 'Server online' : online === false ? 'Server offline' : 'Connecting…',
  }
  const items = navItems(signedIn, s.playing)
  const onSelect = (id: string, info: { reselect: boolean }) => {
    if (info.reselect) {
      nav.toSectionRoot()
      // After the pop has rendered: back to the top of the section's root screen.
      requestAnimationFrame(() => {
        const screens = document.querySelectorAll('.screen')
        for (let i = 0; i < screens.length; i++) {
          const el = screens[i] as HTMLElement
          if (el.classList.contains('screen-hidden')) continue
          el.scrollTop = 0
          const inner = el.querySelectorAll('[data-vscroll]')
          for (let j = 0; j < inner.length; j++) (inner[j] as HTMLElement).scrollTop = 0
        }
      })
      return
    }
    nav.tab({ name: id } as Route)
  }
  return (
    <ShellNav brand={{ name: 'Tube', glyph: 'brand-tube' }} items={items} footerItems={FOOT} barOrder={barOrder(items)} status={status}
      current={props.current} onSelect={onSelect} variant="glass" />
  )
}

function Main(props: { server: string; setServer(url: string | null): void }) {
  const api = useMemo(() => new Api(props.server), [props.server])
  const player = useMemo(() => new Player(api), [api])
  const [stack, setStack] = useState<Entry[]>([{ key: 0, route: { name: 'home' } }])
  const stackRef = useRef(stack)
  const nextKey = useRef(1)
  const root = useRef<HTMLDivElement>(null)
  const useHistory = !isTizen
  // popstate events caused by our own history.go() calls, which must not pop the stack again.
  const ownPops = useRef(0)
  const low = useLow()
  const sheetOpen = useSheetOpen()

  useEffect(() => () => { player.pause() }, [player])

  const nav = useMemo(() => {
    const apply = (next: Entry[]) => {
      stackRef.current = next
      setStack(next)
    }
    const entry = (route: Route): Entry => ({ key: nextKey.current++, route })
    // Drops the top `count` history entries to match a stack that was cut by as many.
    const rewind = (count: number) => {
      if (!useHistory || count <= 0) return
      ownPops.current++
      history.go(-count)
    }
    const n = {
      pop() {
        const s = stackRef.current
        if (s.length > 1) apply(s.slice(0, -1))
      },
      push(route: Route) {
        const s = stackRef.current
        const top = s[s.length - 1].route
        // Opening the same page again (e.g. Now playing twice) does nothing.
        if (top.name === route.name && (top as { id?: string }).id === (route as { id?: string }).id) return
        apply(s.concat([entry(route)]))
        if (useHistory) history.pushState({ tube: true }, '')
      },
      tab(route: Route) {
        const s = stackRef.current
        if (route.name === 'home') {
          if (s.length > 1) {
            apply([s[0]])
            rewind(s.length - 1)
          }
          return
        }
        const top = s[s.length - 1].route
        if (top.name === route.name) return
        // Coming back to a section that is still in the stack keeps it as it was (search results).
        let kept: Entry | null = null
        for (let i = 1; i < s.length; i++) if (s[i].route.name === route.name) kept = s[i]
        if (s.length === 1) n.push(route)
        else {
          // Tabs replace each other: history keeps one entry above home.
          apply([s[0], kept || entry(route)])
          rewind(s.length - 2)
        }
      },
      toSectionRoot() {
        const s = stackRef.current
        const keep = tabOf(s) === 'home' ? 1 : 2
        if (s.length <= keep) return
        apply(s.slice(0, keep))
        rewind(s.length - keep)
      },
      back() {
        if (stackRef.current.length <= 1) {
          leaveApp(player.state.playing)
          return
        }
        if (useHistory) history.back()
        else n.pop()
      },
    }
    return n
  }, [player])

  useEffect(() => {
    if (!useHistory) return
    const onPop = () => {
      if (ownPops.current > 0) ownPops.current--
      else nav.pop()
    }
    window.addEventListener('popstate', onPop)
    return () => window.removeEventListener('popstate', onPop)
  }, [nav])

  // The account: from /api/info, and from any answer that says the sign-in expired (told once).
  useEffect(() => {
    setExpiredHandler(markExpired)
    let lastState = ''
    const off = onAccountChange((a) => {
      if (takeExpiredToast(a.state)) showToast('YouTube Music sign-in expired — sign in again in Settings', true)
      // Another account (or none): the song-row marks of the old one must go.
      if (lastState && a.state !== lastState) resetMarks()
      lastState = a.state
    })
    api.info().then(setAccountFromInfo, () => undefined)
    return off
  }, [api])

  useEffect(() => () => closeSheet(), [])

  useEffect(() => {
    if (root.current) pushScope(root.current)
    setLowReporter((on) => postToHost({ type: 'low', low: on }))
    onHostMessage((cmd) => {
      if (cmd === 'toggle') player.toggle()
      else if (cmd === 'next') player.next()
      else if (cmd === 'prev') player.prev()
      else if (cmd === 'low:on') setLow(true, true)
      else if (cmd === 'low:off') setLow(false, true)
    })
  }, [])

  // Samsung Smart Hub tiles: a click starts the item and opens Now playing over home. The shell keeps the click that
  // launched the app until this runs (Main only mounts after the PIN gate and the media token), and delivers later clicks
  // while the app runs. Latest click wins; anything that is not a play tile is ignored.
  useEffect(() => {
    let latest = 0
    const off = onDeepLink((data) => {
      const target = deepTarget(data)
      if (!target) return
      const mine = ++latest
      playTarget({ api, player }, target).then((ok) => {
        if (mine !== latest) return
        if (!ok) { showToast('Nothing to play there', true); return }
        nav.tab({ name: 'home' })
        nav.push({ name: 'now' })
      }, (e: Error) => {
        if (mine === latest) showToast(e && e.message ? e.message : 'Could not start that', true)
      })
    })
    return () => { latest++; off() }
  }, [api, player, nav])

  // The bottom of the key handler stack: media keys and back.
  useKeys((a) => {
    if (a === 'back') nav.back()
    else if (a === 'playpause') player.toggle()
    else if (a === 'play') player.resume()
    else if (a === 'pause' || a === 'stop') player.pause()
    else if (a === 'next') player.next()
    else if (a === 'prev') player.prev()
    else if (a === 'ff') player.skipBy(10)
    else if (a === 'rew') player.skipBy(-10)
    else return false
    return true
  }, true)

  const ctx: AppCtx = { api, player, nav, server: props.server, setServer: props.setServer }
  const top = stack.length - 1
  // Now playing shows the track, the transport and like / add, so the bar would only repeat it: it hides
  // while that page is on top (the volume moves onto the page), and the stage takes its height.
  const nowOpen = stack[top].route.name === 'now'
  return (
    <Ctx.Provider value={ctx}>
      <div class={'app app-shell' + (nowOpen ? ' now-open' : '')} ref={root} data-f-base="">
        <AppNav current={tabOf(stack)} />
        <div class="app-stage">
            {stack.map((e, i) => {
              const active = i === top
              if (low && !active) return null // low consumption: unmount hidden screens instead of hiding them
              const r = e.route
              if (r.name === 'home') return <Home key={e.key} active={active} />
              if (r.name === 'search') return <Search key={e.key} active={active} />
              if (r.name === 'library') return <LibraryScreen key={e.key} active={active} />
              if (r.name === 'album' || r.name === 'playlist') return <CollectionScreen key={e.key} active={active} kind={r.name} id={r.id} />
              if (r.name === 'artist') return <ArtistScreen key={e.key} active={active} id={r.id} />
              if (r.name === 'now') return <NowPlaying key={e.key} active={active} />
              return <Settings key={e.key} active={active} />
            })}
        </div>
        {nowOpen ? null : <PlayerBar />}
        <SheetHost />
        <ToastHost />
        {/* Held only while a sheet is open, not while music plays: the dialog opens with Later focused. */}
        <UpdateHost serverUrl={props.server} hold={sheetOpen} />
      </div>
    </Ctx.Provider>
  )
}

/** First run on a TV (or when the server moved): ask where the Tube server is. */
function Connect(props: { initial: string; onDone(url: string): void }) {
  const [value, setValue] = useState(props.initial)
  const [status, setStatus] = useState('')
  const [failed, setFailed] = useState(false)
  const wrap = useRef<HTMLDivElement>(null)

  useEffect(() => {
    if (wrap.current) {
      pushScope(wrap.current)
      if (keysMode()) focusInside(wrap.current)
    }
  }, [])

  const tryConnect = () => {
    const url = normalizeServer(value)
    if (!url) {
      setStatus('Type the address of the computer running the Tube server.')
      setFailed(true)
      return
    }
    setStatus('Connecting to ' + url + '...')
    setFailed(false)
    new Api(url).info().then((info) => {
      if (!isTubeServer(info.name)) throw new Error('That is not a Tube server.')
      props.onDone(url)
    }).catch((e: Error) => {
      setStatus(e.message)
      setFailed(true)
    })
  }

  return (
    <div class="connect" ref={wrap}>
      <div class="connect-box">
        <div class="connect-brand">
          <span class="connect-mark" aria-hidden="true" dangerouslySetInnerHTML={{ __html: markSvg }} />
          <h1>Tube</h1>
        </div>
        <p class="connect-lead">Where is your Tube server? Use the IP address of the computer running it, for example <b class="no-liga">192.168.1.20</b>. The port defaults to 7336.</p>
        <div class="field-label">Server address</div>
        <TextField value={value} onInput={setValue} onSubmit={tryConnect} placeholder="192.168.1.20" icon="server" noLiga label="Server address" first autoFocus />
        <div class="connect-actions">
          <Button onClick={tryConnect} primary>Connect</Button>
        </div>
        <p class="connect-status" role="status">{failed ? <ErrorText text={status} /> : status}</p>
      </div>
    </div>
  )
}

/** Where the server is when the page was loaded from it (web browser, Windows app). */
function servedFromServer(): string | null {
  if (isTizen) return null
  const p = location.protocol
  return p === 'http:' || p === 'https:' ? location.origin : null
}

export function App() {
  const [server, setServerState] = useState<string | null>(() => loadServer() || servedFromServer())

  // TV diagnostics go to the Tube server's log (transit-ui shell/remote-log.ts); off without a server.
  useEffect(() => {
    configureRemoteLog(server, '', isTizen ? 'Samsung TV' : isWindowsApp ? 'Windows app' : 'Browser', isTizen)
  }, [server])

  useEffect(() => {
    registerRemoteKeys()
    // The TV boot loader counts a freshly installed UI as good once it got this far.
    markReady()
    document.addEventListener('keydown', onKeyDown)
    // Keys mode (transit-ui): the mouse turns it off, a click does not focus [data-f] (no ring),
    // and the next arrow key starts from the clicked element (setPointerAnchor).
    const uninstallKeys = installKeysMode(document.documentElement, { onPress: setPointerAnchor })
    if (isTizen) document.documentElement.classList.add('tv', 'keys')
    return () => {
      document.removeEventListener('keydown', onKeyDown)
      uninstallKeys()
    }
  }, [])

  const setServer = (url: string | null) => {
    // In the Windows app and the web the page comes from the server, so "forgetting" means the origin again.
    saveServer(url)
    setServerState(url || servedFromServer())
  }

  // Windows app: the frameless window's caption (transit WindowControls).
  const caption = <WindowControls webview={webviewBridge} />
  if (!server) return <><Connect initial={loadServer() || ''} onDone={setServer} />{caption}</>
  // PIN gate: the web asks for a PIN, the installed TV and Windows apps pass with their device key.
  return (
    <>
      <AuthGate key={server} base={server} deviceKey={deviceKey()} appName="Tube" glyph="brand-tube">
        <MediaTokenHold server={server}><Main server={server} setServer={setServer} /></MediaTokenHold>
      </AuthGate>
      {caption}
    </>
  )
}
