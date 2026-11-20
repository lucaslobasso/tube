# CLAUDE.md

Station is a lightweight YouTube Music player: a .NET server does all YouTube work, and one Preact web client runs in the Windows app (WebView2), on Samsung Tizen 5.0/5.5 TVs, and in browsers. See README.md for the user view. Status: v0.1.0. The Windows app and the web client were run end to end on this PC; the TV build was only run in a desktop browser, never on a real TV.

## Layout

- `server/Station.Server/`: .NET 11 Native AOT minimal API. `Music.cs` (WEB_REMIX Innertube calls, cache, visitor id), `Parse.cs` (responses to neutral models), `Resolver.cs` (yt-dlp), `MediaClient.cs` (audio Range proxy), `Images.cs` (art proxy), `TtlCache.cs`, `Models.cs`. Tests in `server/Station.Server.Tests/` with gzipped real responses in `Fixtures/`.
- `client/`: `src/api.ts` (server API + types mirroring `Models.cs`), `src/player.ts` (audio element, queue, radio, Media Session), `src/queue.ts` (pure queue logic), `src/platform.ts` (TV / Windows differences), `src/ui/` (shell `app.tsx`, `focus.ts`, `components.tsx`, `PlayerBar.tsx`, `screens/`). `shells/tizen/` packages the TV app.
- `windows/Station.Windows/`: WinForms + WebView2 shell; starts `server\station-server.exe`, loads the client from the server, tray icon. `windows/publish.ps1` builds the bundle.

## Commands

- Server (in `server/`): `dotnet test`; `dotnet run --project Station.Server` (env `STATION_YTDLP`, `STATION_WEB=../client/dist`).
- Client (in `client/`): `npm run typecheck`, `npm test`, `npm run build`, `npm run build:tizen` (TV build + compatibility guard), `npm run package:tizen`.
- Windows: `pwsh windows/publish.ps1` (web build + AOT server + app into `dist-windows/`).
- Docker: `docker compose -f docker/compose.yaml up -d --build` runs Station plus the shared yt-resolver sidecar (built from `YT_RESOLVER_REPO`, default `../../yt-resolver` relative to `docker/`); Station gets `STATION_RESOLVER_URL=http://yt-resolver:7340`, so its image has no Python, yt-dlp or Deno. The Windows app does not use the sidecar: it bundles the server with yt-dlp in-process (`Resolver.cs`). `RemoteResolver.cs` is the sidecar path (prepare = warm `/resolve`, stream = Range/HEAD passthrough to `/stream`); it is chosen only when `STATION_RESOLVER_URL` is set. Verified 2026-11-20 on Docker Desktop on the dev PC (Range 206 through the containers). CI (`.github/workflows/ci.yml`) builds the Station image alone and smoke-tests it without the sidecar (no audio there).
- After client changes run typecheck, tests and `build:tizen`. After server changes run `dotnet test`.

## How YouTube is used (verified 2026-11-18)

- Metadata: POST `https://music.youtube.com/youtubei/v1/{search,browse,next}` with the WEB_REMIX client, no login. Filtered searches (songs, albums, artists, playlists params in `Music.cs`) return the classic `musicShelfRenderer` shape; the unfiltered search returns a newer layout that is not parsed.
- Home continuations come back empty without `visitorData`; `Music` keeps the first response's visitor id and sends it (context + `X-Goog-Visitor-Id`).
- Playlist tracks continue through the shelf's `continuationItemRenderer` token (`onResponseReceivedActions` in the reply). The section-level continuation leads to related playlists, not tracks.
- Audio: do not extract streams in-house. The IOS client gives plain URLs but only the first chunk downloads without a PO token (403 after). yt-dlp handles this; the server prints `url` and `ext` with format `bestaudio[ext=m4a]` (itag 140, AAC in fragmented MP4). URLs carry `expire=`; the resolver caches until 10 minutes before.
- yt-dlp clients: when a JavaScript runtime (Deno) is installed (winget installs it with yt-dlp, the Docker image ships it), yt-dlp prefers the TV clients (`c=TVHTML5`), and their URLs answered 403 to every client but yt-dlp's own downloader (2026-11-18). `Resolver.Args` passes `--extractor-args youtube:player_client=default,-tv_samsung,-tv,-tv_simply` (`STATION_YTDLP_CLIENTS`); after a refused URL the retry uses yt-dlp's plain defaults. The proxy logs refusals with the client name.
- Images: browsers loading many tiles straight from Google's CDN get part of the burst refused (ERR_BLOCKED_BY_ORB). All art goes through `/api/img`, which only fetches Google/YouTube image hosts (`Images.Allowed`).

## Server rules

- Native AOT: JSON output is source-generated (`StationJson`); responses are read with `JsonDocument` and the `At()` helpers in `Parse.cs`, never reflection. Add new response types to `StationJson`.
- Parsers must never throw on a missing field; one odd item must not break a page.
- Validate every id that reaches YouTube or yt-dlp (`Ids` in `Program.cs`). yt-dlp gets arguments through `ArgumentList` after `--`, never a shell. The audio proxy only follows `https://*.googlevideo.com` URLs (`Resolver.IsYouTubeMedia`).

## Tizen 5.0 (Chromium 63): hard constraints

Same rules as the reel project; `shells/tizen/assemble.mjs` enforces the JS and CSS lists.

- No `Array.flat/flatMap`, `Object.fromEntries`, `replaceAll`, `matchAll`, `trimStart/End`, `Promise.allSettled`, `Promise.prototype.finally`, `globalThis`, `queueMicrotask`, `AbortController`, `ResizeObserver`, `replaceChildren`, `structuredClone`, `.at()`. No dynamic `import()`.
- No CSS flex `gap`, `aspect-ratio`, `inset`, `clamp()`/`min()`/`max()`, `:focus-visible`, `:is()`, `:where()`, `:has()`, `backdrop-filter`, nesting.
- `tsconfig.json` `lib` stays ES2017. Preact stays on v10.
- `loading="lazy"` is only set off-TV (`LAZY` in `components.tsx`).

## Focus and remote

- Focusable things carry `data-f` and `tabIndex={-1}`; arrows pick the nearest one on screen (`ui/focus.ts`). The whole app (rail, screen, player bar) is one scope; hidden screens drop out because they have no size.
- `data-f-first` marks where a screen starts. `Loader` focuses it when data arrives if nothing has focus (screens open before their data).
- `data-vscroll` / `data-hscroll` mark scroll containers that follow focus. `ScreenFrame fixed` turns page scrolling off (Now playing scrolls only its queue).
- Screens see keys first through `useKeys`; the base handler in `Main` does media keys and Back.
- The `keys` class on `<html>` shows focus rings: always on TV, on desktop after an arrow key, cleared by the mouse.

## Performance

- Progress bars update the DOM directly on `timeupdate`; never re-render per tick.
- Track lists render in steps of 60 rows (`TrackList`).
- The player pre-resolves the next track (`/api/prepare`), so skipping is instant; only the very first play waits for yt-dlp (about 2 s).

## Testing and honesty

- Nothing has run on a real TV yet. Be defensive around `tizen.*` and `webapis.*` (try/catch, tolerate missing methods). Unverified on TV: playback of fragmented-MP4 AAC in the Tizen `<audio>` element, background playback, media key registration.
- Do not claim TV behaviour works until it ran on one of the user's TVs (one Tizen 5.0, one 5.5).

## Do not commit

`node_modules`, `dist`, `dist-tizen`, `dist-windows`, `*.wgt`, Tizen certificates (`*.p12`), `bin/`, `obj/`.
