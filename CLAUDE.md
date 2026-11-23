# CLAUDE.md

Tube is a lightweight YouTube Music player: a .NET server does all YouTube work, and one Preact web client runs in the Windows app (WebView2), on Samsung Tizen 5.0/5.5 TVs, and in browsers. See README.md for the user view. Status: v0.1.0. The Windows app and the web client were run end to end on this PC; the TV build was only run in a desktop browser, never on a real TV. Formerly Station (until 0.1.0) and Tunebox; the deprecated shims are listed in README "Formerly Station (and Tunebox)".

## Layout

- `server/Tube.Server/`: .NET 11 Native AOT minimal API. `Music.cs` (WEB_REMIX Innertube calls, cache, visitor ids, signed-in calls), `Account.cs` (cookies.txt, SAPISIDHASH, account state), `Parse.cs` (responses to neutral models), `Resolver.cs` (yt-dlp), `MediaClient.cs` (audio Range proxy), `Images.cs` (art proxy), `TtlCache.cs`, `Models.cs`. Tests in `server/Tube.Server.Tests/` with gzipped real responses in `Fixtures/`.
- `client/`: `src/app-config.json` / `app-config.ts` (TV shell names, imported first in `main.tsx`), `src/api.ts` (server API + types mirroring `Models.cs`), `src/player.ts` (audio element, queue, radio, Media Session), `src/queue.ts` (pure queue logic), `src/platform.ts` (TV / Windows differences), `src/account.ts` (account state, optimistic ratings), `src/library.ts`, `src/ui/` (shell `app.tsx`, `focus.ts`, `components.tsx`, `PlayerBar.tsx`, `overlays.tsx` (toast, action sheet, track menu, playlist picker), `screens/`, `styles.css`). `shells/tizen/` packages the TV app.
- `client/src/ui/transit/`: the shared transit-ui design system (tokens, Fira Code, base components, shell `<Nav>`, `focus-shell`, icons), vendored by `node ../transit-ui/sync.mjs tube` (the repo folder is still `station`, so `--repo` is needed until it is renamed) together with the brand assets in `client/public/`, `client/shells/tizen/icon.png`, the TV shell files in `client/shells/tizen/` (`boot.js`, `assemble-shell.mjs`, `wgt.mjs`) and the Windows `windows/Tube.Windows/tube.ico` / `tray*`. Never edit these copies; `npm run transit:verify` (also in CI) fails when they drift. Change transit-ui and sync instead.
- `server/Tube.Server/RemoteLog.cs`: `POST /api/log` for the TV app's diagnostics (stdout `tvlog ...`, no auth, per-IP rate limit).
- `windows/Tube.Windows/`: WinForms + WebView2 shell; starts `server\tube-server.exe`, loads the client from the server, tray icon. `windows/publish.ps1` builds the bundle.

## Commands

- Server (in `server/`): `dotnet test`; `dotnet run --project Tube.Server` (env `TUBE_YTDLP`, `TUBE_WEB=../client/dist`).
- Client (in `client/`): `npm run typecheck`, `npm test`, `npm run build`, `npm run build:tizen` (TV build + compatibility guard), `npm run package:tizen`.
- Windows: `pwsh windows/publish.ps1` (web build + AOT server + app into `dist-windows/`).
- Docker: `docker compose -f docker/compose.yaml up -d --build` runs Tube plus the shared yt-resolver sidecar (built from `YT_RESOLVER_REPO`, default `../../yt-resolver` relative to `docker/`); Tube gets `TUBE_RESOLVER_URL=http://yt-resolver:7340`, so its image has no Python, yt-dlp or Deno. The Windows app does not use the sidecar: it bundles the server with yt-dlp in-process (`Resolver.cs`). `RemoteResolver.cs` is the sidecar path (prepare = warm `/resolve`, stream = Range/HEAD passthrough to `/stream`); it is chosen only when `TUBE_RESOLVER_URL` is set. Verified 2026-11-20 on Docker Desktop on the dev PC (Range 206 through the containers). CI (`.github/workflows/ci.yml`) builds the Tube image alone and smoke-tests it without the sidecar (no audio there).
- TV app: `npm run wgt` (in `client/`) builds the unsigned `dist-tizen/Tube.wgt` for Apps2Samsung. After client changes run typecheck, tests and `build:tizen`. After server changes run `dotnet test`.

## How YouTube is used (verified 2026-11-18)

- Metadata: POST `https://music.youtube.com/youtubei/v1/{search,browse,next}` with the WEB_REMIX client, no login. Filtered searches (songs, albums, artists, playlists params in `Music.cs`) return the classic `musicShelfRenderer` shape; the unfiltered search returns a newer layout that is not parsed.
- Home continuations come back empty without `visitorData`; `Music` keeps the first response's visitor id and sends it (context + `X-Goog-Visitor-Id`).
- Playlist tracks continue through the shelf's `continuationItemRenderer` token (`onResponseReceivedActions` in the reply). The section-level continuation leads to related playlists, not tracks.
- Audio: do not extract streams in-house. The IOS client gives plain URLs but only the first chunk downloads without a PO token (403 after). yt-dlp handles this; the server prints `url` and `ext` with format `bestaudio[ext=m4a]` (itag 140, AAC in fragmented MP4). URLs carry `expire=`; the resolver caches until 10 minutes before.
- yt-dlp clients: when a JavaScript runtime (Deno) is installed (winget installs it with yt-dlp, the Docker image ships it), yt-dlp prefers the TV clients (`c=TVHTML5`), and their URLs answered 403 to every client but yt-dlp's own downloader (2026-11-18). `Resolver.Args` passes `--extractor-args youtube:player_client=default,-tv_samsung,-tv,-tv_simply` (`TUBE_YTDLP_CLIENTS`); after a refused URL the retry uses yt-dlp's plain defaults. The proxy logs refusals with the client name.
- Images: browsers loading many tiles straight from Google's CDN get part of the burst refused (ERR_BLOCKED_BY_ORB). All art goes through `/api/img`, which only fetches Google/YouTube image hosts (`Images.Allowed`).

## Account (optional, `TUBE_COOKIES`)

- Unverified against live YouTube: no signed-in call was made while building it (tests use trimmed fixtures and a fake handler). Check the library shapes, `like/*`, `browse/edit_playlist`, `playlist/get_add_to_playlist`, `playlist/create` and `account/account_menu` on first real use.
- `Account` reads a Netscape cookies.txt (youtube.com cookies only), re-reads it when the mtime changes (checked at most every 2 s), never writes it and never logs values. No file: anonymous. A file without SAPISID / `__Secure-3PAPISID`, or cookies YouTube refused: expired.
- Signed-in calls add `Cookie`, `Authorization: SAPISIDHASH <ts>_<sha1(ts SAPISID origin)>` (origin `https://music.youtube.com`), `X-Goog-AuthUser: 0`, `X-Origin`, and use their own visitor id. A 401/403 or a response with `logged_in=0` in `serviceTrackingParams` marks the account expired and repeats the call anonymously; account-only calls (library, like, playlists) throw `AccountException` (401 to the client). Every `/api` answer carries `X-Tube-Account: expired` while expired; the client toasts once.
- Every `Music` cache key starts with `Scope` (`a|` / `n|`); the in-process `Resolver` key adds `|a` and passes `--cookies <temp copy>`; `RemoteResolver` sends `X-Resolver-Account` (`TUBE_RESOLVER_ACCOUNT_TOKEN`) while signed in.
- POST routes (`/api/like/{id}`, `/api/playlist/{id}/add`, `/api/playlists`) need `application/json` and an Origin that is the server itself, `null` (TV file://) or localhost (`Post.Refused`), so other web pages cannot change the account.
- Liked songs open as playlist `LM` (`VLLM`). Library artist ids `MPLAUC...` are mapped to the public `UC...` page.

## Server rules

- Native AOT: JSON output and POST bodies are source-generated (`TubeJson`); responses are read with `JsonDocument` and the `At()` helpers in `Parse.cs`, never reflection. Add new response types to `TubeJson`.
- Parsers must never throw on a missing field; one odd item must not break a page.
- Validate every id that reaches YouTube or yt-dlp (`Ids` in `Program.cs`). yt-dlp gets arguments through `ArgumentList` after `--`, never a shell. The audio proxy only follows `https://*.googlevideo.com` URLs (`Resolver.IsYouTubeMedia`).

## Tizen 5.0 (Chromium 63): hard constraints

Same rules as the terminal project (ex reel); `shells/tizen/assemble.mjs` enforces the JS and CSS lists.

- No `Array.flat/flatMap`, `Object.fromEntries`, `replaceAll`, `matchAll`, `trimStart/End`, `Promise.allSettled`, `Promise.prototype.finally`, `globalThis`, `queueMicrotask`, `AbortController`, `ResizeObserver`, `replaceChildren`, `structuredClone`, `.at()`. No dynamic `import()`.
- No CSS flex `gap`, `aspect-ratio`, `inset`, `clamp()`/`min()`/`max()`, `:focus-visible`, `:is()`, `:where()`, `:has()`, `backdrop-filter`, nesting.
- `tsconfig.json` `lib` stays ES2017. Preact stays on v10.
- `loading="lazy"` is only set off-TV (`LAZY` in `components.tsx`).
- Vite's library mode (the TV build) inlines every CSS `url()` asset; `assemble.mjs` writes the Fira Code faces back out to `fonts/` in the app folder, rewrites the `url()`s and fails on any relative `url()` that does not resolve.

## Focus and remote

- Focusable things carry `data-f` and `tabIndex={-1}`; arrows pick the nearest one on screen (`ui/focus.ts`). The whole app (rail, screen, player bar) is one scope; hidden screens drop out because they have no size.
- `data-f-first` marks where a screen starts. `Loader` focuses it when data arrives if nothing has focus (screens open before their data).
- `data-vscroll` / `data-hscroll` mark scroll containers that follow focus. `ScreenFrame fixed` turns page scrolling off (Now playing scrolls only its queue).
- Screens see keys first through `useKeys`; the base handler in `Main` does media keys and Back.
- The `keys` class on `<html>` is keys mode: always on TV, on desktop after an arrow key, cleared by the mouse. Screens and `Loader` only move focus by themselves in keys mode; a mouse click does not focus `[data-f]` elements (no ring after a click), and the next arrow key starts from the clicked element. Only ever `classList.add/remove` on `<html>` (`html.tv` drives the TV layout); hover styles are gated behind `html:not(.tv)`.
- The shell nav is transit-ui `<Nav>` (rail >=900px and on TV, bottom bar below). The app root is the single focus scope with `data-f-base`; `focus.ts` `move()` goes through `shellMove` (Left/Down enters the nav on the current tab, Right/Up returns; Up/Down along the rail stay on it). The lit tab is `tabOf(stack)` (entry 1, the section, else home); choosing the current tab again pops to the section root and scrolls to the top.
- Sliders (seek on Now playing, volume in the bar) are focusable `.slider-custom` elements: Left/Right adjust them (`useSliderKeys` in `PlayerBar.tsx`).
- The action sheet (`overlays.tsx` `SheetHost`, hosted once in `Main`) pushes its own focus scope, takes Back through `useKeys`, and returns focus to its opener. Signed in, track rows get a menu button (Right from a row); the Library tab (`library` icon) shows only while signed in. Like is `heart`/`heart-filled`; the transit icon set has no thumbs, so Dislike uses `eye-off`.

## TV shell (transit-ui `tvshell`: self-update + remote log)

- The Tizen app is a loader (`shells/tizen/boot.js`, ES5) plus a bundled UI. The Docker image serves the current UI at `/tv/` (`dist-tizen/tv`, copied to `/app/web/tv` by `docker/Dockerfile`, `TUBE_WEB=/app/web`); the TV checks `/tv/manifest.json` and updates itself. The Windows bundle's server and `dotnet run` have no `/tv`, so only the Docker server updates TVs.
- `boot.js`, `assemble-shell.mjs`, `wgt.mjs` and `src/ui/transit/src/shell/` are vendored (`use: ["tvshell"]` in transit-ui's config): never edit them.
- `src/app-config.json`: id `tube`, name, `storagePrefix` `tube:` (the same prefix as `store.ts`), `tokenHeader: null`, `wgtName`. `dbName` / `stateKey` are not set, so they default to `tube-ui` / `tube.shell`: **never change them** once a TV has the app (`app-config.test.ts` pins them). `SHELL_MIN` (in `assemble.mjs`) stays 1 until the UI needs a newer loader.
- `markReady()` runs on App mount; `ui/update.tsx` wraps the shared update UI (`UpdateHost` in `Main`, `TvAppPanel` in Settings). The update dialog is held only while the action sheet is open (`useSheetOpen`), never during playback. Update now reloads the page and stops the music; the shared dialog focuses Later first.
- `installRemoteLog()` is in `main.tsx`, `configureRemoteLog()` follows the server in `App`; `rlog` is called for audio element errors (`Player.onError`), failed API calls and failed `/api/prepare`. Server: `RemoteLog.cs` (tests in `RemoteLogTests.cs`, which also holds the `TubeApp` host factory); `/tv` is CORS `*` (no-cache like all static files) and excluded from the SPA fallback. Debug on the TV: `docker logs tube | grep tvlog`.

## Low consumption

- One flag (`client/src/low.ts`, localStorage `tube:low`): `q=low` on `/api/stream` and `/api/prepare` (in-process `Resolver` uses the `LowFormat` selector with its own cache key; `RemoteResolver` forwards `&q=low` to yt-resolver), `preload='metadata'`, no `prepareNext()`, art sizes through `artPx()`, hidden screens unmounted. Never interrupts the current track.
- Windows: `tube.json` `lowConsumption` is watched (debounced, retried) and sent to the page as `low:on`/`low:off`; the page asks with `{type:'hello'}` on start and reports toggles with `{type:'low'}`. Writes to tube.json are text edits (the file is JSONC). Low + minimized/hidden sets `MemoryUsageTargetLevel = Low`; never `TrySuspend`.

## Performance

- Progress bars update the DOM directly on `timeupdate`; never re-render per tick.
- The player bar is always shown at a fixed height (`--player-h`, a "Nothing playing" state when idle); `.app-stage` stops above it and above the phone tab bar (`--nav-offset-bottom`).
- Track lists render in steps of 60 rows (`TrackList`).
- The player pre-resolves the next track (`/api/prepare`), so skipping is instant; only the very first play waits for yt-dlp (about 2 s).

## Testing and honesty

- Nothing has run on a real TV yet. Be defensive around `tizen.*` and `webapis.*` (try/catch, tolerate missing methods). Unverified on TV: playback of fragmented-MP4 AAC in the Tizen `<audio>` element, background playback, media key registration.
- Do not claim TV behaviour works until it ran on one of the user's TVs (one Tizen 5.0, one 5.5).

## Version

One source: `client/package.json`. Vite injects it (`__APP_VERSION__`, `src/version.ts`, shown in Settings), `shells/tizen/assemble.mjs` writes it into the packaged `config.xml`, and `windows/publish.ps1` passes it to the Windows app build.

## Do not commit

`node_modules`, `dist`, `dist-tizen`, `dist-windows`, `*.wgt`, Tizen certificates (`*.p12`), `bin/`, `obj/`.
