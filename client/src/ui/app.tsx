// App shell: server connection, the screen stack, the side rail, the player bar, and the
// single place where key presses arrive.

import { createContext } from 'preact'
import { useContext, useEffect, useMemo, useRef, useState } from 'preact/hooks'
import type { ComponentChildren } from 'preact'
import { Api, normalizeServer } from '../api'
import { actionFor, isTizen, leaveApp, onHostMessage, registerRemoteKeys } from '../platform'
import type { Action } from '../platform'
import { Player } from '../player'
import { loadServer, saveServer } from '../store'
import { focusEl, focused, move, pushScope } from './focus'
import { Button, Icon, TextField } from './components'
import { PlayerBar } from './PlayerBar'
import { ArtistScreen } from './screens/Artist'
import { CollectionScreen } from './screens/Collection'
import { Home } from './screens/Home'
import { NowPlaying } from './screens/NowPlaying'
import { Search } from './screens/Search'
import { Settings } from './screens/Settings'

export type Route =
  | { name: 'home' }
  | { name: 'search' }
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
    document.documentElement.className = 'keys'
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
export function ScreenFrame(props: { active: boolean; class?: string; fixed?: boolean; children: ComponentChildren }) {
  const ref = useRef<HTMLDivElement>(null)
  const last = useRef<HTMLElement | null>(null)
  useEffect(() => {
    const el = ref.current
    if (!el) return
    const onFocusIn = (e: FocusEvent) => {
      const t = e.target as HTMLElement
      const holder = t && t.closest ? (t.closest('[data-f]') as HTMLElement | null) : null
      if (holder) last.current = holder
    }
    el.addEventListener('focusin', onFocusIn)
    return () => el.removeEventListener('focusin', onFocusIn)
  }, [])
  useEffect(() => {
    const el = ref.current
    if (!props.active || !el) return
    // Wait a frame: the screen has just been unhidden and has no layout yet.
    const id = requestAnimationFrame(() => {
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

function Rail(props: { current: string }) {
  const { nav } = useApp()
  const item = (key: Route['name'], label: string, icon: string) => (
    <button
      type="button"
      class={'rail-item' + (props.current === key ? ' rail-current' : '')}
      data-f=""
      tabIndex={-1}
      onClick={() => nav.tab({ name: key } as Route)}
    >
      <Icon name={icon} />
      <span>{label}</span>
    </button>
  )
  return (
    <nav class="rail">
      <div class="brand"><span class="brand-dot" />Station</div>
      {item('home', 'Home', 'home')}
      {item('search', 'Search', 'search')}
      {item('now', 'Now playing', 'queue')}
      <div class="rail-fill" />
      {item('settings', 'Settings', 'settings')}
    </nav>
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

  useEffect(() => () => { player.pause() }, [player])

  const nav = useMemo(() => {
    const apply = (next: Entry[]) => {
      stackRef.current = next
      setStack(next)
    }
    const entry = (route: Route): Entry => ({ key: nextKey.current++, route })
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
        if (useHistory) history.pushState({ station: true }, '')
      },
      tab(route: Route) {
        const s = stackRef.current
        if (route.name === 'home') {
          if (s.length > 1) {
            const extra = s.length - 1
            apply([s[0]])
            if (useHistory) history.go(-extra)
          }
          return
        }
        const top = s[s.length - 1].route
        if (top.name === route.name) return
        // Coming back to a section that is still in the stack keeps it as it was (search results).
        let kept: Entry | null = null
        for (let i = 1; i < s.length; i++) if (s[i].route.name === route.name) kept = s[i]
        if (s.length === 1) n.push(route)
        else apply([s[0], kept || entry(route)])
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
    const onPop = () => nav.pop()
    window.addEventListener('popstate', onPop)
    return () => window.removeEventListener('popstate', onPop)
  }, [nav])

  useEffect(() => {
    if (root.current) pushScope(root.current)
    onHostMessage((cmd) => {
      if (cmd === 'toggle') player.toggle()
      else if (cmd === 'next') player.next()
      else if (cmd === 'prev') player.prev()
    })
  }, [])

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
  const current = stack[top].route.name
  return (
    <Ctx.Provider value={ctx}>
      <div class="app" ref={root}>
        <div class="main">
          <Rail current={current} />
          <div class="content">
            {stack.map((e, i) => {
              const active = i === top
              const r = e.route
              if (r.name === 'home') return <Home key={e.key} active={active} />
              if (r.name === 'search') return <Search key={e.key} active={active} />
              if (r.name === 'album' || r.name === 'playlist') return <CollectionScreen key={e.key} active={active} kind={r.name} id={r.id} />
              if (r.name === 'artist') return <ArtistScreen key={e.key} active={active} id={r.id} />
              if (r.name === 'now') return <NowPlaying key={e.key} active={active} />
              return <Settings key={e.key} active={active} />
            })}
          </div>
        </div>
        <PlayerBar />
      </div>
    </Ctx.Provider>
  )
}

/** First run on a TV (or when the server moved): ask where the Station server is. */
function Connect(props: { initial: string; onDone(url: string): void }) {
  const [value, setValue] = useState(props.initial)
  const [status, setStatus] = useState('')
  const wrap = useRef<HTMLDivElement>(null)

  useEffect(() => {
    if (wrap.current) {
      pushScope(wrap.current)
      focusInside(wrap.current)
    }
  }, [])

  const tryConnect = () => {
    const url = normalizeServer(value)
    if (!url) {
      setStatus('Type the address of the computer running the Station server.')
      return
    }
    setStatus('Connecting to ' + url + '...')
    new Api(url).info().then((info) => {
      if (info.name !== 'station' && info.name !== 'tunebox' /* old name */) throw new Error('That is not a Station server.')
      props.onDone(url)
    }, (e: Error) => setStatus(e.message))
  }

  return (
    <div class="connect" ref={wrap}>
      <div class="connect-box">
        <h1><span class="brand-dot" />Station</h1>
        <p>Where is your Station server? Use the IP address of the computer running it, for example <b>192.168.1.20</b>. The port defaults to 7336.</p>
        <TextField value={value} onInput={setValue} onSubmit={tryConnect} placeholder="192.168.1.20" first autoFocus />
        <Button onClick={tryConnect} primary>Connect</Button>
        <p class="connect-status">{status}</p>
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

  useEffect(() => {
    registerRemoteKeys()
    document.addEventListener('keydown', onKeyDown)
    const onMouse = () => { if (!isTizen) document.documentElement.className = '' }
    document.addEventListener('mousedown', onMouse)
    if (isTizen) document.documentElement.className = 'keys'
    return () => {
      document.removeEventListener('keydown', onKeyDown)
      document.removeEventListener('mousedown', onMouse)
    }
  }, [])

  const setServer = (url: string | null) => {
    // In the Windows app and the web the page comes from the server, so "forgetting" means the origin again.
    saveServer(url)
    setServerState(url || servedFromServer())
  }

  if (!server) return <Connect initial={loadServer() || ''} onDone={setServer} />
  return <Main key={server} server={server} setServer={setServer} />
}
