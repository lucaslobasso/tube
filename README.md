# Tube

A small, fast YouTube Music player for Windows and Samsung TVs (Tizen 5.0 and 5.5).

Search, browse home, albums, playlists and artists, and play with an endless radio after your pick, like YouTube Music does. No ads, no video. Works without an account; with your YouTube account (optional, Google sign-in, see [Account](#youtube-account)) Home and the Library tab show your liked songs, playlists and artists, plus likes and add to playlist. The TV app is a small script (about 26 KB gzipped) meant for 2019 and 2020 Samsung TVs.

> Unofficial. Tube uses YouTube Music's private web API and [yt-dlp](https://github.com/yt-dlp/yt-dlp). It is for personal use, is not affiliated with Google or YouTube, and can break when YouTube changes things.

## How it fits together

```
 Windows app (WebView2) ─┐
 Samsung TV app ─────────┼──>  Tube server (Docker)  ──>  YouTube Music (search, pages)
 any browser ────────────┘     (port 7336)        ──>  yt-resolver (yt-dlp) ──> audio stream
```

The apps never talk to YouTube directly. The server does the YouTube work: it reads search results and pages from YouTube Music's private API, asks the yt-resolver sidecar (which runs yt-dlp) for each song's audio, and streams the audio (AAC) and album art to the apps. That keeps the TV app tiny, and when YouTube breaks something there is one place to fix it, usually by updating yt-dlp.

## Requirements

- **Server:** Docker (the only way it runs): the Tube container plus the shared yt-resolver container.
- **Windows app:** a thin client of that server. Windows 10 or 11 with the .NET 11 Desktop Runtime. WebView2 ships with Windows 11.
- **TV:** a Samsung TV on Tizen 5.0 or newer, Tizen Studio on a PC, and Developer Mode on the TV. See [client/shells/tizen/README.md](client/shells/tizen/README.md).

## Install

### Server in Docker

The compose file runs two containers: the Tube server (a slim image with no yt-dlp) and the shared [yt-resolver](https://github.com/lucaslobasso/yt-resolver) sidecar, which carries yt-dlp (updated on every start), Deno and ffmpeg and does the audio work. Clone yt-resolver next to this repo (or set `YT_RESOLVER_REPO` to its folder); compose builds it from there. If you already run yt-resolver for Terminal, remove the `yt-resolver` service and `depends_on` from the compose file and set `TUBE_RESOLVER_URL` to that instance.

```
docker compose -f docker/compose.yaml up -d --build
```

Then point the TV app at this machine's IP; the Windows app uses `http://localhost:7336` by default (set `"server"` in `tube.json` for another address). When playback breaks after a YouTube change, `docker restart yt-resolver` updates yt-dlp. Settings go in `docker/compose.yaml` (or a `.env` next to it): `TUBE_REGION`, `TUBE_LANG`, `TUBE_PORT`, `YTR_PORT`, `YTR_TOKEN` (optional shared secret), `YTR_UPDATE_YTDLP`, `YT_RESOLVER_REPO`, and for the account `TUBE_GOOGLE_CLIENT_ID`, `TUBE_GOOGLE_CLIENT_SECRET` and `TUBE_DATA_DIR` (see below).

CI builds and smoke-tests the image on every push and publishes `ghcr.io/lucaslobasso/tube:latest` from `main` (private: `docker login ghcr.io` before pulling).

### Windows

1. Start the server container (above).
2. Build and install: `pwsh windows/publish.ps1; pwsh windows/install.ps1` (to `%LOCALAPPDATA%\Programs\Tube`, with a Start menu shortcut; add `-DesktopShortcut` for one on the desktop, `-Uninstall` to remove). Or unzip `Tube-<version>-win-x64.zip` anywhere. The install also removes the `server\` folder, `web\` and `yt-dlp.exe` left by older bundles.
3. Run Tube. It loads the web client from the server; if the container is not running it shows a page with a Retry button.

### Samsung TV

Tube is not in the Samsung store. You sideload it once; after that it updates itself from your Tube server (when that server is the Docker image).

**Install (first time)**

1. Put the TV in Developer Mode: open **Apps**, type `12345` on the remote, turn **Developer mode** on, enter the IP address of the PC that will run Apps2Samsung as the host PC, then restart the TV.
2. Build the package:

   ```bash
   cd client
   npm install
   npm run wgt      # builds the TV app and writes client/dist-tizen/Tube.wgt (unsigned)
   ```

3. Open [Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung), pick the TV, choose a custom `.wgt` and select `client/dist-tizen/Tube.wgt`. Keep the default certificate and install.
4. Open Tube on the TV and type the address of your Tube server (host and port, for example `192.168.1.10:7336`).

"Author certificate not match" means an older build signed with another certificate is installed: uninstall it first, then install again.

The TV uses the Docker server (or `dotnet run` in `server/` with a yt-resolver, for development).

**Updates**

The installed app is a small loader plus a copy of the interface. The Docker image also carries the current TV interface (served at `/tv/`). After you deploy a new image, the TV shows **Update available** (Update now / Later) a few seconds after launch, or use **Settings > TV app > Check for updates**. Updating downloads the interface, checks it against the server's checksums, stores it on the TV and restarts the app: **the music stops** (Later is focused first, so a stray Enter does not interrupt a song). Later launches start the stored interface without waiting for the network. The prompt waits only while a menu is open, not while music plays.

`dotnet run` serves no `/tv/` folder, so a TV that uses them gets no updates; reinstall with Apps2Samsung. Reinstall also when the app says **A new TV app is needed** (the loader or the app manifest changed).

**Troubleshooting**

- The TV sends its errors (audio element failures, failed API calls) to the server log: `docker logs tube | grep tvlog`. The endpoint has no login, like the rest of the API; it is capped in size and rate.
- If an update does not start (no first screen within 10 seconds, or an error before it), the app restarts on the previous version and says so; it does not offer that version again on its own (a manual check does). **Settings > TV app > Use bundled version** drops downloaded updates.
- Signing with your own Tizen Studio certificate instead (`npm run package:tizen`), setup and debugging are described in [client/shells/tizen/README.md](client/shells/tizen/README.md).

This has not been tried on a real TV yet. Expect rough edges and please report them.

### Any browser

Open `http://<server>:7336/`. The server serves the same web client.

## Settings

Windows app, `tube.json` next to `Tube.exe` (comments allowed):

| Key | Default | What it does |
|---|---|---|
| `server` | `""` | Address of the Tube server (the Docker container), e.g. `"http://192.168.1.20:7336"`. Empty: `http://localhost:7336`. |
| `closeToTray` | `false` | Closing the window keeps the music playing in the tray. |
| `deviceKey` | `""` | PIN gate: the server's `TRANSIT_DEVICE_KEY`. The app sends it as `X-Transit-Device` to the server only, so it skips the PIN. `install.ps1 -DeviceKey <key>` writes it (or reads `TRANSIT_DEVICE_KEY` from `personal-arr\.env` when the file has none; never printed). |
| `lowConsumption` | `false` | Low consumption mode (see below). The file is watched: editing it switches the mode live. The tray menu and the Settings screen write it too (a text edit, comments are kept). |

**Low consumption** (Settings screen, tray menu in the Windows app, or `lowConsumption` in `tube.json`): for gaming while music plays. Audio comes from the smallest AAC stream (itag 139, about 48 kbps, `q=low` on `/api/stream` and `/api/prepare`; the yt-resolver sidecar needs `kind=audio&q=low` support), artwork is requested at half size, the next track is not preloaded, and screens you left are unmounted. In the Windows app, WebView2 is also asked to trim memory while the window is minimized or hidden (never suspended, so the music keeps playing). It applies from the next track; the current one is never interrupted. The web setting is stored per browser (`tube:low`); in the Windows app `tube.json` wins.

Server, environment variables:

| Variable | Default | What it does |
|---|---|---|
| `TUBE_PORT` | `7336` | Port to listen on (all interfaces). |
| `TUBE_RESOLVER_URL` | (unset) | Base URL of a yt-resolver, e.g. `http://yt-resolver:7340`. Required for audio: unset, `/api/stream` and `/api/prepare` answer 503 and `/api/info` reports no extractor (browsing and the account still work). |
| `TUBE_RESOLVER_TOKEN` | (unset) | Sent as `X-Resolver-Token` when the resolver has `YTR_TOKEN` set. |
| `TUBE_LANG` | `en` | Language of titles and shelves. |
| `TUBE_REGION` | (from IP) | Two-letter region for charts and home, e.g. `AR`. |
| `TUBE_WEB` | `web` next to the server | Folder of the web client it serves. |
| `TUBE_CLIENT_VERSION` | built in | WEB_REMIX client version sent to YouTube; bump it if YouTube starts refusing requests. |
| `TUBE_GOOGLE_CLIENT_ID`, `TUBE_GOOGLE_CLIENT_SECRET` | (unset) | Google OAuth client ("TVs and Limited Input devices"). Both set: Settings offers Google sign-in. See [Account](#youtube-account). |
| `TUBE_DATA` | `<app dir>/data` (Docker: `/data`) | Writable folder for the sign-in (`google.json`). |

The TV app stores its server address on the TV (Settings screen).

### YouTube account

Optional. Sign-in is Google OAuth with the official YouTube Data API: you sign in once with a code, and it lasts until you revoke it (no cookies to re-export). The account lives on the server (all apps share it); the apps never see the tokens.

One-time Google Cloud setup (about 5 minutes):

1. At console.cloud.google.com create a project and enable **YouTube Data API v3**.
2. OAuth consent screen: External, add yourself, then **Publish app** (In production). Leaving it in Testing makes Google expire the sign-in every 7 days. Unverified is fine for personal use (you click through a warning once).
3. Credentials → Create OAuth client ID → type **TVs and Limited Input devices**. Put the ID and secret in `TUBE_GOOGLE_CLIENT_ID` / `TUBE_GOOGLE_CLIENT_SECRET` (Docker: `.env` next to `docker/compose.yaml`) and restart the container.

Then in any app open Settings → Account → **Sign in with Google**, go to the address shown on your phone or computer and type the code. The refresh token is stored in `TUBE_DATA` (Docker: `docker/data/`, or `TUBE_DATA_DIR`).

Signed in: Home shows only your data (liked songs, your playlists, the artists of your liked songs, most liked first), a **Library** tab has the same, private playlists open like any other, and Now playing and each track's menu (the `⋮` button, or Right from a row) have Like, Dislike and Add to playlist (pick a playlist or create a private one). With sign-in configured but nobody signed in, Home shows a sign-in prompt instead of anonymous recommendations. Not available through the official API: saved albums, other people's playlists you saved, history. Liked songs are your liked videos in the Music category. Audio is always fetched anonymously. Quota: 10,000 units/day per Google project (a like or add costs 50, a page of a list 1), far more than one household uses.

If you revoke access in your Google account, Settings says "Sign-in expired": sign in again there.

### PIN lock (shared transit users)

Optional, shared with Terminal, Line and Route (transit-ui 0.5.0, `docs/integration.md` section 12). Off until the server has `TRANSIT_SECRET`, and not required while there is no user. Then every browser must sign in with a per-user 4-8 digit PIN (users live in one `users.json` on the `/transit` volume, `TRANSIT_DIR` in `docker/compose.yaml`, the same file for every app). Add the first user with `printf '1234
' | docker exec -i tube /app/tube-server --transit-set-pin <name>` or from Settings > Users; Settings > Account signs out. The installed TV app (`TRANSIT_DEVICE_KEY=<key> npm run wgt` in `client/`, then reinstall the `.wgt` once) and the Windows app (`deviceKey` in `tube.json`) skip the PIN with the device key. TV images and audio use a 12 h `?tt=` media token instead of a header. Always open: `/tv/` (TV update bundle), `/api/log`, the static page, `/api/auth/{state,users,login}`. Google sign-in needs no public callback (the server polls Google), so nothing else is open.

Security: anyone who can reach the server (and gets past the PIN lock, if on) can use the account (browse the library, like, add to playlists). Keep it on your LAN. Requests that change the account need a JSON body and come only from the server's own page, the TV app or a local dev server.

### Formerly Station (and Tunebox)

Tube was called Station until v0.1.0, and Tunebox before that. Deprecated compatibility, to be dropped later:

- Server: `TUBE_*` variables fall back to `STATION_*`, then `TUNEBOX_*` (`Options.Get`). The compose file only reads `TUBE_*` from `.env`, so rename those.
- Server name: the web client (Connect) and the Windows app (`ServerClient`) accept servers whose `/api/info` name is `tube`, `station` or `tunebox`.
- Web client: saved `station:*` and `tunebox:*` settings move to `tube:*` (`store.ts` `migrateOldKeys`).
- Windows app: `%LOCALAPPDATA%\Station` (or `\Tunebox`) moves to `%LOCALAPPDATA%\Tube`; `station.json` (or `tunebox.json`) is renamed to `tube.json`.
- `windows/install.ps1`: `Move-FromStation` and `Move-FromTunebox` stop the old app, copy its settings, move its data folder, and remove the old `Programs\Station` / `Programs\Tunebox` install and its shortcuts.

## Using it

- **Search**: songs, artists, albums and playlists. Playing a song starts its radio.
- **Album / playlist**: Play, Shuffle, or pick a track.
- **Artist**: top songs, albums, singles, related artists, and the artist's Radio.
- **Now playing**: cover, progress, shuffle the rest of the queue, repeat (off, all, one), and two tabs: Up next (the queue) and Album (the playing song's album; pick a track to play the album from there). Signed in: Like, Dislike, Add to playlist.
- **Library** (signed in): liked songs (Play, Shuffle, or the whole list), playlists, albums, artists, recently played.
- When a list ends, Tube carries on with a radio from the last track.
- **Windows**: keyboard media keys, the Windows volume overlay and Bluetooth headset buttons control playback. The tray icon has Play/Pause, Next and Previous. Space toggles play; arrow keys move like on the TV.

## Troubleshooting

| Problem | Fix |
|---|---|
| Songs do not play, Settings says there is no resolver | The server has no yt-resolver: run it (compose) and set `TUBE_RESOLVER_URL`. |
| Songs stopped playing after working before | YouTube changed something. Update yt-dlp: `docker restart yt-resolver`. |
| Search and home fail with a 502 | YouTube refused the API call. Try again later, or set a newer `TUBE_CLIENT_VERSION`. |
| The TV cannot connect | Check the PC's IP, that the containers run, and that the firewall allows port 7336. |
| "YouTube Music sign-in expired" | Google refused the saved sign-in (access revoked, or the Cloud app is still in Testing: 7-day limit). Sign in again in Settings → Account; publish the app to production to stop it recurring. |
| The first song takes a few seconds | Normal: yt-resolver resolves it. The next track is resolved ahead, so it starts at once. |

## Development

```
cd server && dotnet test                     # server tests (parsers run against real captured responses)
cd client && npm install && npm test         # client tests
cd client && npm run dev                     # web client on Vite, proxying /api to a server on :7336
cd client && npm run build:tizen             # TV build + Chromium 63 compatibility guard
pwsh windows/publish.ps1                     # Windows app in dist-windows/
```

Run the server from source with `cd server && dotnet run --project Tube.Server` (set `TUBE_WEB=../client/dist` to also serve the web client). Audio needs a yt-resolver: `docker compose -f docker/compose.yaml up yt-resolver` and `TUBE_RESOLVER_URL=http://localhost:7340` (publish its port first), or point it at the one in personal-arr.

When a YouTube response shape changes, capture a fresh response, put it gzipped in `server/Tube.Server.Tests/Fixtures/`, and the parser tests show what broke.

## Layout

- `server/`: .NET 11 Native AOT server (`Tube.Server`) and its tests.
- `client/`: TypeScript + Preact web client, one UI for Windows, TV and browsers. `shells/tizen/` packages it for TVs.
- `windows/`: the Windows app (WinForms + WebView2), `publish.ps1` and `install.ps1`.
- `docker/`: `Dockerfile` (web client + AOT server on a slim runtime image), `compose.yaml` (Tube + yt-resolver).
- `.github/workflows/ci.yml`: tests, TV build, image build and smoke test; pushes the image from `main` and `v*` tags.
