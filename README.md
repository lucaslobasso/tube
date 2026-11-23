# Tube

A small, fast YouTube Music player for Windows and Samsung TVs (Tizen 5.0 and 5.5).

Search, browse home, albums, playlists and artists, and play with an endless radio after your pick, like YouTube Music does. No ads, no video. Works without an account; with your YouTube Music account (optional, see [Account](#youtube-music-account)) you get your own Home, a Library tab, likes and playlists. The TV app is a small script (about 26 KB gzipped) meant for 2019 and 2020 Samsung TVs.

> Unofficial. Tube uses YouTube Music's private web API and [yt-dlp](https://github.com/yt-dlp/yt-dlp). It is for personal use, is not affiliated with Google or YouTube, and can break when YouTube changes things.

## How it fits together

```
 Windows app (WebView2) ─┐
 Samsung TV app ─────────┼──>  Tube server  ──>  YouTube Music (search, pages)
 any browser ────────────┘     (port 7336)     ──>  yt-dlp ──> audio stream
```

The apps never talk to YouTube directly. The server does the YouTube work: it reads search results and pages from YouTube Music's private API, asks yt-dlp for each song's audio URL, and streams the audio (AAC) and album art to the apps. That keeps the TV app tiny, and when YouTube breaks something there is one place to fix it, usually by updating yt-dlp.

## Requirements

- **Server:** Windows (the Windows app bundles it) or anything that runs .NET 11. Plus **yt-dlp**: `winget install yt-dlp.yt-dlp`, or put `yt-dlp.exe` next to `Tube.exe`.
- **Windows app:** Windows 10 or 11 with the .NET 11 Desktop Runtime. WebView2 ships with Windows 11.
- **TV:** a Samsung TV on Tizen 5.0 or newer, Tizen Studio on a PC, and Developer Mode on the TV. See [client/shells/tizen/README.md](client/shells/tizen/README.md).

## Install

### Server in Docker (recommended for the TV)

The compose file runs two containers: the Tube server (a slim image with no yt-dlp) and the shared [yt-resolver](https://github.com/lucaslobasso/yt-resolver) sidecar, which carries yt-dlp (updated on every start), Deno and ffmpeg and does the audio work. Clone yt-resolver next to this repo (or set `YT_RESOLVER_REPO` to its folder); compose builds it from there. If you already run yt-resolver for Terminal, remove the `yt-resolver` service and `depends_on` from the compose file and set `TUBE_RESOLVER_URL` to that instance.

```
docker compose -f docker/compose.yaml up -d --build
```

Then point the TV app at this machine's IP, and in the Windows app set `"server": "http://localhost:7336"` in `tube.json` so it uses the container instead of its bundled server. When playback breaks after a YouTube change, `docker restart yt-resolver` updates yt-dlp. Settings go in `docker/compose.yaml` (or a `.env` next to it): `TUBE_REGION`, `TUBE_LANG`, `TUBE_PORT`, `YTR_PORT`, `YTR_TOKEN` (optional shared secret), `YTR_UPDATE_YTDLP`, `YT_RESOLVER_REPO`, and for the account `TUBE_ACCOUNT_DIR` and `TUBE_ACCOUNT_TOKEN` (see below). The Windows app is unchanged: it still bundles the server and runs yt-dlp in-process.

CI builds and smoke-tests the image on every push and publishes `ghcr.io/lucaslobasso/tube:latest` from `main` (private: `docker login ghcr.io` before pulling).

### Windows

1. Install yt-dlp: `winget install yt-dlp.yt-dlp`.
2. Build and install: `pwsh windows/publish.ps1; pwsh windows/install.ps1` (to `%LOCALAPPDATA%\Programs\Tube`, with a Start menu shortcut; add `-DesktopShortcut` for one on the desktop, `-Uninstall` to remove). Or unzip `Tube-<version>-win-x64.zip` anywhere.
3. Run Tube. It starts its own server in the background and stops it when you quit.

Windows asks once whether `tube-server` may use the network. Allow it on private networks if the TV should use this PC's server.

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

The TV can use the Windows app's server while the app is open, or a server you run on its own (the Docker image, or `server	ube-server.exe` from the Windows bundle, or `dotnet run` in `server/`).

**Updates**

The installed app is a small loader plus a copy of the interface. The Docker image also carries the current TV interface (served at `/tv/`). After you deploy a new image, the TV shows **Update available** (Update now / Later) a few seconds after launch, or use **Settings > TV app > Check for updates**. Updating downloads the interface, checks it against the server's checksums, stores it on the TV and restarts the app: **the music stops** (Later is focused first, so a stray Enter does not interrupt a song). Later launches start the stored interface without waiting for the network. The prompt waits only while a menu is open, not while music plays.

The Windows bundle's server and `dotnet run` serve no `/tv/` folder, so a TV that uses them gets no updates; reinstall with Apps2Samsung. Reinstall also when the app says **A new TV app is needed** (the loader or the app manifest changed).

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
| `server` | `""` | Use a server elsewhere, e.g. `"http://192.168.1.20:7336"`. Empty starts the bundled one. |
| `port` | `7336` | Port of the bundled server. |
| `ytDlp` | `""` | Path to yt-dlp. Empty: `yt-dlp.exe` next to `Tube.exe`, else PATH. |
| `closeToTray` | `false` | Closing the window keeps the music playing in the tray. |
| `cookies` | `""` | Path to a YouTube Music `cookies.txt` for the bundled server (`TUBE_COOKIES`). Empty: no account. |
| `lowConsumption` | `false` | Low consumption mode (see below). The file is watched: editing it switches the mode live. The tray menu and the Settings screen write it too (a text edit, comments are kept). |

**Low consumption** (Settings screen, tray menu in the Windows app, or `lowConsumption` in `tube.json`): for gaming while music plays. Audio comes from the smallest AAC stream (itag 139, about 48 kbps, `q=low` on `/api/stream` and `/api/prepare`; the yt-resolver sidecar needs `kind=audio&q=low` support), artwork is requested at half size, the next track is not preloaded, and screens you left are unmounted. In the Windows app, WebView2 is also asked to trim memory while the window is minimized or hidden (never suspended, so the music keeps playing). It applies from the next track; the current one is never interrupted. The web setting is stored per browser (`tube:low`); in the Windows app `tube.json` wins.

Server, environment variables:

| Variable | Default | What it does |
|---|---|---|
| `TUBE_PORT` | `7336` | Port to listen on (all interfaces). |
| `TUBE_YTDLP` | `yt-dlp` | yt-dlp command or path (in-process mode). |
| `TUBE_RESOLVER_URL` | (unset) | Base URL of a yt-resolver, e.g. `http://yt-resolver:7340`. When set, audio comes from it and yt-dlp is not run in the server (the Docker setup). Unset: yt-dlp runs in-process (the Windows app). |
| `TUBE_RESOLVER_TOKEN` | (unset) | Sent as `X-Resolver-Token` when the resolver has `YTR_TOKEN` set. |
| `TUBE_LANG` | `en` | Language of titles and shelves. |
| `TUBE_REGION` | (from IP) | Two-letter region for charts and home, e.g. `AR`. |
| `TUBE_WEB` | `web` next to the server | Folder of the web client it serves. |
| `TUBE_YTDLP_CLIENTS` | `default,-tv_samsung,-tv,-tv_simply` | yt-dlp's YouTube clients (`player_client`); `none` lets yt-dlp choose. The TV clients are left out because their audio URLs are refused to anything but yt-dlp's own downloader. |
| `TUBE_CLIENT_VERSION` | built in | WEB_REMIX client version sent to YouTube; bump it if YouTube starts refusing requests. |
| `TUBE_COOKIES` | (unset) | Path to a YouTube Music `cookies.txt` (Netscape format). Read only, re-read when it changes. See [Account](#youtube-music-account). |
| `TUBE_RESOLVER_ACCOUNT_TOKEN` | (unset) | Sent as `X-Resolver-Account` while signed in, so yt-resolver resolves audio with the account too. Must equal the resolver's `YTR_ACCOUNT_TOKEN`. |

The TV app stores its server address on the TV (Settings screen).

### YouTube Music account

Optional. The account lives on the server (all apps that use it share it); the apps never see the cookies.

1. Open a private (incognito) browser window and sign in at music.youtube.com.
2. Export the cookies of that window as `cookies.txt` in Netscape format (any "cookies.txt" browser extension), then close the window without signing out (signing out ends the session the cookies belong to).
3. Save the file where the server reads it: `TUBE_COOKIES`; in Docker, `docker/account/cookies.txt` (or `TUBE_ACCOUNT_DIR`), mounted read-only into both containers, and set `TUBE_ACCOUNT_TOKEN` in `.env` to a long random string so yt-resolver also plays with the account. In the Windows app, `"cookies"` in `tube.json`. The file must be readable by the container user.
4. No restart needed: the server re-reads the file when it changes. Settings → Account shows "Signed in as ...".

Signed in: Home is your personalized feed, a **Library** tab shows your liked songs, playlists, albums, artists and recent plays, Now playing and each track's menu (the `⋮` button, or Right from a row) have Like, Dislike and Add to playlist (pick a playlist or create a private one), and audio is fetched with the account (Premium quality, age-restricted songs). When YouTube refuses the cookies (they expire, or you signed out), the server carries on anonymously, Settings says "Sign-in expired" and the apps show a one-time note: export the cookies again.

Security: anyone who can reach the server can use the account (browse the library, like, add to playlists). Keep it on your LAN. Requests that change the account need a JSON body and come only from the server's own page, the TV app or a local dev server.

### Formerly Station (and Tunebox)

Tube was called Station until v0.1.0, and Tunebox before that. Deprecated compatibility, to be dropped later:

- Server: `TUBE_*` variables fall back to `STATION_*`, then `TUNEBOX_*` (`Options.Get`). The compose file only reads `TUBE_*` from `.env`, so rename those.
- Server name: the web client (Connect) and the Windows app (`ServerHost`) accept servers whose `/api/info` name is `tube`, `station` or `tunebox`.
- Web client: saved `station:*` and `tunebox:*` settings move to `tube:*` (`store.ts` `migrateOldKeys`).
- Windows app: `%LOCALAPPDATA%\Station` (or `\Tunebox`) moves to `%LOCALAPPDATA%\Tube`; `station.json` (or `tunebox.json`) is renamed to `tube.json`.
- `windows/install.ps1`: `Move-FromStation` and `Move-FromTunebox` stop the old app, copy its settings (and a `yt-dlp.exe` next to it), move its data folder, and remove the old `Programs\Station` / `Programs\Tunebox` install and its shortcuts.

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
| Songs do not play, Settings says yt-dlp is missing | Install yt-dlp (`winget install yt-dlp.yt-dlp`) or set `ytDlp` / `TUBE_YTDLP`. |
| Songs stopped playing after working before | YouTube changed something. Update yt-dlp: `winget upgrade yt-dlp.yt-dlp` or `yt-dlp -U`. |
| Search and home fail with a 502 | YouTube refused the API call. Try again later, or set a newer `TUBE_CLIENT_VERSION`. |
| The TV cannot connect | Check the PC's IP, that the server runs, and that Windows Firewall allows `tube-server` on private networks. |
| "YouTube Music sign-in expired" | The cookies were refused. Export `cookies.txt` again (step 2 above) and replace the file; no restart needed. |
| The first song takes a few seconds | Normal: yt-dlp resolves it. The next track is resolved ahead, so it starts at once. |

## Development

```
cd server && dotnet test                     # server tests (parsers run against real captured responses)
cd client && npm install && npm test         # client tests
cd client && npm run dev                     # web client on Vite, proxying /api to a server on :7336
cd client && npm run build:tizen             # TV build + Chromium 63 compatibility guard
pwsh windows/publish.ps1                     # Windows bundle in dist-windows/
```

Run the server from source with `cd server && dotnet run --project Tube.Server` (set `TUBE_WEB=../client/dist` to also serve the web client).

When a YouTube response shape changes, capture a fresh response, put it gzipped in `server/Tube.Server.Tests/Fixtures/`, and the parser tests show what broke.

## Layout

- `server/`: .NET 11 Native AOT server (`Tube.Server`) and its tests.
- `client/`: TypeScript + Preact web client, one UI for Windows, TV and browsers. `shells/tizen/` packages it for TVs.
- `windows/`: the Windows app (WinForms + WebView2), `publish.ps1` and `install.ps1`.
- `docker/`: `Dockerfile` (web client + AOT server on a slim runtime image), `compose.yaml` (Tube + yt-resolver).
- `.github/workflows/ci.yml`: tests, TV build, image build and smoke test; pushes the image from `main` and `v*` tags.
