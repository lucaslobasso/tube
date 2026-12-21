# CLAUDE.md

Tube is a lightweight YouTube Music player: a .NET server does all YouTube work, and one Preact web client runs in the Windows app (WebView2), on Samsung Tizen 5.0/5.5 TVs, and in browsers. See README.md for the user view. The TV build has only been run in a desktop browser so far. Formerly Station (until 0.1.0) and Tunebox; the deprecated migration shims are listed in README "Update".

## Layout

- `server/Tube.Server/`: .NET 11 Native AOT minimal API. `Music.cs` (anonymous WEB_REMIX Innertube calls, cache, visitor ids), `GoogleAuth.cs` (OAuth device flow, tokens, account state), `YouTubeData.cs` (Data API library, ratings, playlists), `Parse.cs` (responses to neutral models), `Resolver.cs` (`ResolveException`, `IsYouTubeMedia`, the 503 text), `RemoteResolver.cs` (yt-resolver sidecar), `MediaClient.cs` (audio Range proxy), `Images.cs` (art proxy), `TtlCache.cs`, `Models.cs`. Tests in `server/Tube.Server.Tests/` with gzipped real responses in `Fixtures/`.
- `client/`: `src/app-config.json` / `app-config.ts` (TV shell names, imported first in `main.tsx`), `src/api.ts` (server API + types mirroring `Models.cs`), `src/player.ts` (audio element, queue, radio, Media Session), `src/queue.ts` (pure queue logic), `src/platform.ts` (TV / Windows differences), `src/account.ts` (account state, optimistic ratings), `src/library.ts`, `src/ui/` (shell `app.tsx`, `focus.ts`, `components.tsx`, `PlayerBar.tsx`, `overlays.tsx` (toast, action sheet, track menu, playlist picker), `screens/`, `styles.css`). `shells/tizen/` packages the TV app.
- `client/src/ui/transit/`: the shared transit-ui design system (tokens, Fira Code, base components, shell `<Nav>`, `focus-shell`, icons), vendored by `node ../transit-ui/sync.mjs tube` together with the brand assets in `client/public/`, `client/shells/tizen/icon.png`, the TV shell files in `client/shells/tizen/` (`boot.js`, `assemble-shell.mjs`, `wgt.mjs`) and the Windows `windows/Tube.Windows/tube.ico` / `tray*`. Never edit these copies; `npm run transit:verify` (also in CI) fails when they drift. Change transit-ui and sync instead. Since transit-ui 0.4.0 surfaces are solid (no blur, sheen, glow or ambient gradients; see transit-ui `DESIGN.md`); never put `backdrop-filter` or blurred artwork in app CSS. The player bar and the Now playing queue are solid transit surfaces; on the web the screens run under the bar.
- `server/Tube.Server/RemoteLog.cs`: `POST /api/log` for the TV app's diagnostics (stdout `tvlog ...`, no auth, per-IP rate limit).
- `windows/Tube.Windows/`: WinForms + WebView2 shell; thin client of the Docker server only (`ServerClient.cs`: `server` in tube.json, default `http://localhost:7336`; no server is started, unreachable shows the Retry page). Tray icon. `windows/publish.ps1` builds the app only; `install.ps1` also deletes `server\`, `web\`, `yt-dlp.exe` left by old bundles.

## PIN gate (transit-ui 0.5.0, docs/integration.md section 12 there)

- Server: `server/Tube.Server/Transit/TransitAuth.cs` is vendored (never edit). `Program.cs`: `TransitAuth.RunCli(args)` first, `AddTransitAuth(AppName "Tube")`, `UseTransitAuth()` right after CORS (CORS uses `WithTransitHeaders()`), `MapTransitAuth()`. Gated: all of `/api`; open = TransitAuth defaults (`/healthz`, `/tv`, `/api/log`, `/api/auth/{state,users,login}`), the SPA files draw the gate. The Google device flow is polled by the server, no public callback. Off without `TRANSIT_SECRET`; with no users it is not required. Env `TRANSIT_SECRET`, `TRANSIT_DEVICE_KEY`, `TRANSIT_USERS` (`/transit/users.json`, `/transit` is a writable volume in the image; the Dockerfile web stage must `COPY server/Tube.Server/Transit/` for `transit:verify`). Tests: `PinGateTests.cs` (gate off, no user, 401, device key, `tt`, login, CORS).
- Tube's own 401 (Google account, `AccountException`: "expired" / "anonymous") is not the gate's: the client only calls `notifyUnauthorized()` for the gate's "Sign in to ..." body.
- Client: `App` wraps `Main` in `AuthGate` (appName Tube) and `MediaTokenHold` (`ui/auth.tsx`). `api.ts` adds `authHeaders` / `authCredentials` to every fetch; with a device key (TV) `streamUrl` / `img` get `?tt=` from `setMediaToken` (kept by `keepMediaToken`, the app waits for the first token). Settings has `AccountPanel` + `UsersPanel` (`createAuthUi` in `ui/auth.tsx`). Any new media URL (`<audio>`, `<img>`, CSS background) must go through `Api` so it gets the token.
- TV: `.wgt` built with `TRANSIT_DEVICE_KEY=<key> npm run wgt`; `SHELL_VERSION` is 3 (2 for the PIN gate, 3 for Smart Hub tiles). `SHELL_MIN` in `assemble.mjs` stays 1: raise it to 2 once all TVs have the new .wgt (until then an old TV fails on 401 once the gate is on).
- Windows: `tube.json` `deviceKey`; `MainForm.Start` injects `X-Transit-Device` for `server.Url/*` (all resource and source kinds) via `WebResourceRequested`; `ServerClient.Ensure` sends it too and counts a 401 as "a server answers". `install.ps1 -DeviceKey` or the `TRANSIT_DEVICE_KEY` environment variable (the script also looks for a `.env` in a sibling deployment repo), written as a text edit, never printed.

## Smart Hub Preview (transit-ui 0.6.0, docs/integration.md section 14 there)

- Tiles on the TV home bar while Tube is hovered. Server: `Transit/TransitPreview.cs` is vendored (never edit). `Recent.cs` = `RecentStore` (`<TUBE_DATA>/recent.json`, buckets per transit user, "" for no users and for the device key; one entry per kind + id, newest first, cap 30; atomic write) behind `POST /api/recent {kind track|album|playlist|artist, id, title, subtitle, image}` (`Post.Refused` rules; playlist ids lose `VL`; images must pass `Images.Allowed`). `Preview.cs` + `MapTransitPreview` in `Program.cs`: `GET /tv/preview.json` = section "Jump back in" (recents, collections before tracks, at most 12) then "Your playlists" (`YouTubeData.Library().Playlists` when signed in), 20 tiles in all, `Library` failures skipped, any exception = empty preview. The device key (`?k=`, user "device") sees everybody's recents, a PIN user only theirs. Tiles: action_data `{"a":"play","id","kind"}`, playable; images via `/tv/preview/img?u=<url>&k=` (under the preview paths so `?k=` passes the gate; `Preview.Sized` asks Google for 300x300 `=wN-hN` / `=sN-c`, ytimg gets `hqdefault`); ratio 1by1 for Google art, 4by3 for ytimg thumbnails (Data API playlists).
- Client: `src/recent.ts` (`noteRecent` called by `Player.playSong`, `CollectionScreen`, Library liked, Artist play/radio; `deepTarget` / `playTarget`); `Main` in `ui/app.tsx` calls transit `onDeepLink` once it mounts (after the PIN gate and media token, so a cold-launch click waits pending in the shell), plays the item (track = its radio) and shows home + Now playing; latest click wins, a toast on failure. `SHELL_VERSION` is 3; `SHELL_MIN` stays 1 (the helpers are no-ops on older loaders).
- TV build: `TRANSIT_PREVIEW_URL=http://<pc-ip>:7336/tv/preview.json [TRANSIT_DEVICE_KEY=<key>] npm run wgt` (the config.xml block lives in the `.wgt` only). Unverified on a real TV: whether a sideloaded install shows tiles, the click launching or resuming the app, autoplay on launch.

## Frameless window (Windows app)

The window has no native title bar (transit-ui 0.3.3, docs/integration.md section 11 there). `windows/Tube.Windows/WindowChrome.cs` (the same file in Terminal, Tube and Line; keep them in step) removes the caption in `WM_NCCALCSIZE` (side and bottom frames stay: native resize, DWM shadow, Win11 corners), and a transparent layered child window above the WebView2 (`WS_EX_LAYERED | WS_EX_NOREDIRECTIONBITMAP`, clipped to the page's rects) answers `WM_NCHITTEST` with `HTCAPTION` / `HTMINBUTTON` / `HTMAXBUTTON` / `HTCLOSE` / `HTTOP*` and forwards the non-client mouse to the form, so `DefWindowProc` drags, Aero-snaps, maximizes on double-click and shows Snap Layouts. Why not WebView2's `app-region: drag`: it only drags (no caption buttons, so no Snap Layouts), and the WebView2 child HWND hides the page from the form's own hit testing. Do not call `DwmExtendFrameIntoClientArea` (measured: it stops the Snap Layouts flyout). `app.manifest` declares Windows 10/11; a layered child window needs it. The page side is transit `WindowControls` (mounted in `App` with `webviewBridge` from `platform.ts`; close respects `closeToTray`); it reports its drag / button rects as `{type:'chrome'}` and posts `window:min|max|close`; the host answers `window-state:*`, `window-active:*`, `window-hover:*`, `window-press:*`. The retry page carries `WindowChrome.PageCaption` (drag bar + the same buttons). `--data-dir <folder>` runs a separate dev instance (own WebView2 profile, window.json, single-instance lock). Placement: `MainForm.EnsureOnScreen` / `OnScreen` move the window to the screen under the cursor when its top strip is not visible on any screen (on show from the tray, after a display change, on startup); a second launch sets the named event `<lock>.Show` (fallback: `FindWindow` by title) and the first instance runs `ShowFromTray`.

## Commands

- Server (in `server/`): `dotnet test`; `dotnet run --project Tube.Server` (env `TUBE_WEB=../client/dist`, `TUBE_RESOLVER_URL`; audio needs a yt-resolver: `docker compose -f docker/compose.yaml up yt-resolver` with its port published, or point at an existing yt-resolver).
- Client (in `client/`): `npm run typecheck`, `npm test`, `npm run build`, `npm run build:tizen` (TV build + compatibility guard), `npm run package:tizen`.
- Windows: `pwsh windows/publish.ps1` (the app only, into `dist-windows/`).
- Docker: `docker compose -f docker/compose.yaml up -d --build` runs Tube plus the shared yt-resolver sidecar (image `ghcr.io/lucaslobasso/yt-resolver`; `--build` rebuilds only Tube); Tube gets `TUBE_RESOLVER_URL=http://yt-resolver:7340`, so its image has no Python, yt-dlp or Deno. `RemoteResolver.cs` is the sidecar path (prepare = warm `/resolve`, stream = Range/HEAD passthrough to `/stream`); there is no in-process yt-dlp: with `TUBE_RESOLVER_URL` unset `/api/stream` and `/api/prepare` answer 503 `{"error":"yt-resolver is not configured (TUBE_RESOLVER_URL)"}` and `/api/info` has `extractor:false`. No app runs a Windows-side server; servers are Docker-only. CI (`.github/workflows/ci.yml`) builds the Tube image alone and smoke-tests it without the sidecar (no audio there).
- TV app: `npm run wgt` (in `client/`) builds the unsigned `dist-tizen/Tube.wgt` for Apps2Samsung. After client changes run typecheck, tests and `build:tizen`. After server changes run `dotnet test`.

## How YouTube is used (verified 2026-11-18)

- Metadata: POST `https://music.youtube.com/youtubei/v1/{search,browse,next}` with the WEB_REMIX client, no login. Filtered searches (songs, albums, artists, playlists params in `Music.cs`) return the classic `musicShelfRenderer` shape; the unfiltered search returns a newer layout that is not parsed.
- Home continuations come back empty without `visitorData`; `Music` keeps the first response's visitor id and sends it (context + `X-Goog-Visitor-Id`).
- Playlist tracks continue through the shelf's `continuationItemRenderer` token (`onResponseReceivedActions` in the reply). The section-level continuation leads to related playlists, not tracks.
- Audio: do not extract streams in-house. The IOS client gives plain URLs but only the first chunk downloads without a PO token (403 after). yt-dlp (inside yt-resolver) handles this: format `bestaudio[ext=m4a]` (itag 140, AAC in fragmented MP4); yt-resolver caches the URLs.
- yt-dlp clients (TV-client 403s, Deno) are yt-resolver's business now; this server never runs yt-dlp.
- Images: browsers loading many tiles straight from Google's CDN get part of the burst refused (ERR_BLOCKED_BY_ORB). All art goes through `/api/img`, which only fetches Google/YouTube image hosts (`Images.Allowed`).

## Account (optional, Google OAuth + YouTube Data API v3)

- Replaced the cookies.txt account (2026-11-28): exported cookies rotate and die within weeks. `TUBE_COOKIES` / `TUBE_RESOLVER_ACCOUNT_TOKEN` are ignored (one startup line). OAuth on YouTube Music's internal API (ytmusicapi style) was rejected as unreliable; yt-dlp cannot use OAuth, so audio is always anonymous (no `X-Resolver-Account`).
- Tests use hand-written fixtures shaped like the documented responses. Write calls (like/dislike, add to playlist, create playlist) have little live coverage.
- `GoogleAuth.cs`: device flow (`oauth2.googleapis.com/device/code`, scope `youtube`, background poll handling `authorization_pending` / `slow_down` / `access_denied` / `expired_token`), refresh token + channel name in `<TUBE_DATA>/google.json` (atomic write), access token cached and refreshed under 60 s left (one shared refresh), `invalid_grant` = expired (file kept), logout revokes + deletes. Needs `TUBE_GOOGLE_CLIENT_ID` / `TUBE_GOOGLE_CLIENT_SECRET` (client type "TVs and Limited Input devices"; the Cloud app must be In production or tokens die after 7 days). Never log tokens, device codes or the secret.
- `YouTubeData.cs` (`googleapis.com/youtube/v3`, Bearer): library = `playlists.list mine` + liked videos (`myRating=like`, `categoryId` 10 only) + artists = the channels of the liked songs, most liked first, Topic/VEVO names merged (`NormName`; subscriptions are not used: they mix in tech/gaming/gear channels); `albums` / `history` are always empty (not in the API). `LM`/`LL` = liked music; other playlists load anonymously first, then through the Data API when signed in (private playlists). Ratings `videos.getRating` / `videos.rate`, `playlistItems.insert`, `playlists.insert` (private). 401 → one forced refresh, then expired + `AccountException`; `quotaExceeded` → 503 without marking expired. Library lists cached ~60 s, cleared on writes.
- Home: login not configured → anonymous Innertube home; configured but not signed in → `{"shelves":[]}` (the client shows a sign-in prompt); signed in → shelves Liked songs (`kind:"liked"`, `open:"LM"`), Your playlists, Artists (from liked songs). Never mix anonymous recommendations into a signed-in home (user's choice).
- Routes: `GET /api/account` `{state, name?, userCode?, verificationUrl?, expiresAt?, error?, loginAvailable}`, `POST /api/account/login`, `POST /api/account/logout`; `/api/info` has `account` (anonymous / pending / signedIn / expired), `accountName`, `accountLogin`. `X-Tube-Account: expired` on every `/api` answer while expired; the client toasts once. Client: `ui/SignIn.tsx` (Settings > Account; polls every 3 s while pending), `account.ts` `refreshAccount`.
- POST routes (`/api/account/*`, `/api/like/{id}`, `/api/playlist/{id}/add`, `/api/playlists`) need `application/json` and an Origin that is the server itself, `null` (TV file://) or localhost (`Post.Refused`), so other web pages cannot change the account.
- Artist pages: the server tags shelves `kind` `albums` (when the Albums carousel links to the discography it is replaced by the full album list: continuations, cap 200, EPs and singles dropped), `singles` and `similar`; `songs` = top songs (up to 100). The client keeps the hero and shows tabs Albums / Singles & EPs / Top songs / Similar (`ui/artistTabs.ts`: only tabs with content, first one open; fallback by shelf title or all-artist items; untagged playlists/videos shelves are dropped). Shelves render as the wrapping grid, Top songs as a `TrackList`. Now playing has tabs Up next / Lyrics (`GET /api/lyrics/{id}`, only when `GET /api/track/{id}` says `lyrics`) / Album / Artist (the artist's albums grid).
- Server artist details: `albums` / `singles` replace the Albums / Singles & EPs carousels with their discography pages (split by `IsFullAlbum`); `similar` = the artist-card carousel; other shelves stay untagged. `songs` = the Top songs playlist (VL..., first 100) when it loads, else the page's songs; every extra call falls back silently.
- `GET /api/track/{id}` = `{album?, artist?, lyrics}` (one `next` call, cached 6 h, the Lyrics tab's `MPLY...` browse id kept server-side); `GET /api/lyrics/{id}` = `{text, source?}` from that browse's `musicDescriptionShelfRenderer`, 404 `{error}` when none.

## Server rules

- Native AOT: JSON output and POST bodies are source-generated (`TubeJson`); responses are read with `JsonDocument` and the `At()` helpers in `Parse.cs`, never reflection. Add new response types to `TubeJson`.
- Parsers must never throw on a missing field; one odd item must not break a page.
- Validate every id that reaches YouTube or yt-resolver (`Ids` in `Program.cs`). Audio hosts are only `*.googlevideo.com` (`Resolver.IsYouTubeMedia`).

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
- The shell nav is transit-ui `<Nav>` (rail >=900px and on TV, bottom bar below). The app root is the single focus scope with `data-f-base`; `focus.ts` `move()` goes through `shellMove` (Left/Down enters the nav on the current tab, Right/Up returns; Up/Down along the rail stay on it). Items (`ui/tabs.ts`, transit 0.3.2 order): Search, Home, Library (signed in only), Playing (a dot while playing), then Settings in the footer; the phone bar puts Search in the middle (`barOrder`: Home, Library, Search, Playing, Settings). The lit tab is `tabOf(stack)` (entry 1, the section, else home); choosing the current tab again pops to the section root and scrolls to the top. Nav footer (`AppNav`): Settings, then `status` = server reachability tracked by every `Api` request (`serverReachable` / `onReachableChange` in `api.ts`) next to the clock. No now-playing mini (the player bar shows the track) and no account item (Settings > Account, the first panel).
- Sliders (seek on Now playing, volume in the bar) are focusable `.slider-custom` elements: Left/Right adjust them (`useSliderKeys` in `PlayerBar.tsx`).
- The action sheet (`overlays.tsx` `SheetHost`, hosted once in `Main`) pushes its own focus scope, takes Back through `useKeys`, and returns focus to its opener. Signed in, track rows get a menu button (Right from a row); the Library tab (`library` icon) shows only while signed in. Like is `heart`/`heart-filled`; the transit icon set has no thumbs, so Dislike uses `eye-off`.

## TV shell (transit-ui `tvshell`: self-update + remote log)

- The Tizen app is a loader (`shells/tizen/boot.js`, ES5) plus a bundled UI. The Docker image serves the current UI at `/tv/` (`dist-tizen/tv`, copied to `/app/web/tv` by `docker/Dockerfile`, `TUBE_WEB=/app/web`); the TV checks `/tv/manifest.json` and updates itself. `dotnet run` has no `/tv`, so only the Docker server updates TVs.
- `boot.js`, `assemble-shell.mjs`, `wgt.mjs` and `src/ui/transit/src/shell/` are vendored (`use: ["tvshell"]` in transit-ui's config): never edit them.
- `src/app-config.json`: id `tube`, name, `storagePrefix` `tube:` (the same prefix as `store.ts`), `tokenHeader: null`, `wgtName`. `dbName` / `stateKey` are not set, so they default to `tube-ui` / `tube.shell`: **never change them** once a TV has the app (`app-config.test.ts` pins them). `SHELL_MIN` (in `assemble.mjs`) stays 1 until the UI needs a newer loader.
- `markReady()` runs on App mount; `ui/update.tsx` wraps the shared update UI (`UpdateHost` in `Main`, `TvAppPanel` in Settings). The update dialog is held only while the action sheet is open (`useSheetOpen`), never during playback. Update now reloads the page and stops the music; the shared dialog focuses Later first.
- `installRemoteLog()` is in `main.tsx`, `configureRemoteLog()` follows the server in `App`; `rlog` is called for audio element errors (`Player.onError`), failed API calls and failed `/api/prepare`. Server: `RemoteLog.cs` (tests in `RemoteLogTests.cs`, which also holds the `TubeApp` host factory); `/tv` is CORS `*` (no-cache like all static files) and excluded from the SPA fallback. Debug on the TV: `docker logs tube | grep tvlog`.

## Discord presence (Windows app)

- `tube.json` `discordClientId` (the public Application ID; empty = off, read at start). The page's `{type:'state'}` message (`Player.postState`) carries album, `thumb` (Google's own URL via `thumb()`, never `api.img()`: that one is local and may hold a media token), position, duration and loading; position and duration are the audio element's only once it holds the current track (`audioId`). `DiscordPresence.cs` (no package) speaks Discord's local IPC pipe (`discord-ipc-0..9`, handshake, SET_ACTIVITY, type 2 Listening) on one background loop: ~1 s debounce, 5 updates per 20 s, paused or no title clears, loading while playing keeps the old activity, retry every 30 s only while playing, a close with code 4000 (bad id) stops it until restart.

## Low consumption

- One flag (`client/src/low.ts`, localStorage `tube:low`): `q=low` on `/api/stream` and `/api/prepare` (`RemoteResolver` forwards `&q=low` to yt-resolver), `preload='metadata'`, no `prepareNext()`, art sizes through `artPx()`, hidden screens unmounted. Never interrupts the current track.
- Windows: `tube.json` `lowConsumption` is watched (debounced, retried) and sent to the page as `low:on`/`low:off`; the page asks with `{type:'hello'}` on start and reports toggles with `{type:'low'}`. Writes to tube.json are text edits (the file is JSONC). Low + minimized/hidden sets `MemoryUsageTargetLevel = Low`; never `TrySuspend`.

## Performance

- Progress bars update the DOM directly on `timeupdate`; never re-render per tick.
- The player bar is always shown at a fixed height (`--player-h`, a "Nothing playing" state when idle); `.app-stage` stops above it and above the phone tab bar (`--nav-offset-bottom`).
- Track lists render in steps of 60 rows (`TrackList`).
- The player pre-resolves the next track (`/api/prepare`), so skipping is instant; only the very first play waits for yt-resolver (about 2 s).

## Testing and honesty

- Nothing has run on a real TV yet. Be defensive around `tizen.*` and `webapis.*` (try/catch, tolerate missing methods). Unverified on TV: playback of fragmented-MP4 AAC in the Tizen `<audio>` element, background playback, media key registration.
- Do not claim TV behaviour works until it ran on a real TV (ideally one Tizen 5.0 and one 5.5).

## Version

One source: `client/package.json`. Vite injects it (`__APP_VERSION__`, `src/version.ts`, shown in Settings), `shells/tizen/assemble.mjs` writes it into the packaged `config.xml`, and `windows/publish.ps1` passes it to the Windows app build.

## Do not commit

`node_modules`, `dist`, `dist-tizen`, `dist-windows`, `*.wgt`, Tizen certificates (`*.p12`), `bin/`, `obj/`.
