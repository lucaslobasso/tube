# Station

A small, fast YouTube Music player for Windows and Samsung TVs (Tizen 5.0 and 5.5).

Search, browse home, albums, playlists and artists, and play with an endless radio after your pick, like YouTube Music does. No account, no ads, no video. The TV app is a 15 KB (gzipped) script that runs well on 2019 and 2020 Samsung TVs.

> Unofficial. Station uses YouTube Music's private web API and [yt-dlp](https://github.com/yt-dlp/yt-dlp). It is for personal use, is not affiliated with Google or YouTube, and can break when YouTube changes things.

## How it fits together

```
 Windows app (WebView2) ─┐
 Samsung TV app ─────────┼──>  Station server  ──>  YouTube Music (search, pages)
 any browser ────────────┘     (port 7336)     ──>  yt-dlp ──> audio stream
```

The apps never talk to YouTube directly. The server does the YouTube work: it reads search results and pages from YouTube Music's private API, asks yt-dlp for each song's audio URL, and streams the audio (AAC) and album art to the apps. That keeps the TV app tiny, and when YouTube breaks something there is one place to fix it, usually by updating yt-dlp.

## Requirements

- **Server:** Windows (the Windows app bundles it) or anything that runs .NET 11. Plus **yt-dlp**: `winget install yt-dlp.yt-dlp`, or put `yt-dlp.exe` next to `Station.exe`.
- **Windows app:** Windows 10 or 11 with the .NET 11 Desktop Runtime. WebView2 ships with Windows 11.
- **TV:** a Samsung TV on Tizen 5.0 or newer, Tizen Studio on a PC, and Developer Mode on the TV. See [client/shells/tizen/README.md](client/shells/tizen/README.md).

## Install

### Server in Docker (recommended for the TV)

The compose file runs two containers: the Station server (a slim image with no yt-dlp) and the shared [yt-resolver](https://github.com/lucaslobasso/yt-resolver) sidecar, which carries yt-dlp (updated on every start), Deno and ffmpeg and does the audio work. Clone yt-resolver next to this repo (or set `YT_RESOLVER_REPO` to its folder); compose builds it from there. If you already run yt-resolver for Reel, remove the `yt-resolver` service and `depends_on` from the compose file and set `STATION_RESOLVER_URL` to that instance.

```
docker compose -f docker/compose.yaml up -d --build
```

Then point the TV app at this machine's IP, and in the Windows app set `"server": "http://localhost:7336"` in `station.json` so it uses the container instead of its bundled server. When playback breaks after a YouTube change, `docker restart yt-resolver` updates yt-dlp. Settings go in `docker/compose.yaml` (or a `.env` next to it): `STATION_REGION`, `STATION_LANG`, `STATION_PORT`, `YTR_PORT`, `YTR_TOKEN` (optional shared secret), `YTR_UPDATE_YTDLP`, `YT_RESOLVER_REPO`. The Windows app is unchanged: it still bundles the server and runs yt-dlp in-process.

CI builds and smoke-tests the image on every push and publishes `ghcr.io/lucaslobasso/station:latest` from `main` (private: `docker login ghcr.io` before pulling).

### Windows

1. Install yt-dlp: `winget install yt-dlp.yt-dlp`.
2. Build and install: `pwsh windows/publish.ps1; pwsh windows/install.ps1` (to `%LOCALAPPDATA%\Programs\Station`, with a Start menu shortcut; add `-DesktopShortcut` for one on the desktop, `-Uninstall` to remove). Or unzip `Station-<version>-win-x64.zip` anywhere.
3. Run Station. It starts its own server in the background and stops it when you quit.

Windows asks once whether `station-server` may use the network. Allow it on private networks if the TV should use this PC's server.

### Samsung TV

Follow [client/shells/tizen/README.md](client/shells/tizen/README.md) to build and install `Station.wgt`. On first start, type the IP of the PC running the server. The TV can use the Windows app's server while the app is open, or a server you run on its own:

```
server\station-server.exe          (from the Windows bundle; or `dotnet run` in server/)
```

### Any browser

Open `http://<server>:7336/`. The server serves the same web client.

## Settings

Windows app, `station.json` next to `Station.exe` (comments allowed):

| Key | Default | What it does |
|---|---|---|
| `server` | `""` | Use a server elsewhere, e.g. `"http://192.168.1.20:7336"`. Empty starts the bundled one. |
| `port` | `7336` | Port of the bundled server. |
| `ytDlp` | `""` | Path to yt-dlp. Empty: `yt-dlp.exe` next to `Station.exe`, else PATH. |
| `closeToTray` | `false` | Closing the window keeps the music playing in the tray. |
| `lowConsumption` | `false` | Low consumption mode (see below). The file is watched: editing it switches the mode live. The tray menu and the Settings screen write it too (a text edit, comments are kept). |

**Low consumption** (Settings screen, tray menu in the Windows app, or `lowConsumption` in `station.json`): for gaming while music plays. Audio comes from the smallest AAC stream (itag 139, about 48 kbps, `q=low` on `/api/stream` and `/api/prepare`; the yt-resolver sidecar needs `kind=audio&q=low` support), artwork is requested at half size, the next track is not preloaded, and screens you left are unmounted. In the Windows app, WebView2 is also asked to trim memory while the window is minimized or hidden (never suspended, so the music keeps playing). It applies from the next track; the current one is never interrupted. The web setting is stored per browser (`station:low`); in the Windows app `station.json` wins.

Server, environment variables:

| Variable | Default | What it does |
|---|---|---|
| `STATION_PORT` | `7336` | Port to listen on (all interfaces). |
| `STATION_YTDLP` | `yt-dlp` | yt-dlp command or path (in-process mode). |
| `STATION_RESOLVER_URL` | (unset) | Base URL of a yt-resolver, e.g. `http://yt-resolver:7340`. When set, audio comes from it and yt-dlp is not run in the server (the Docker setup). Unset: yt-dlp runs in-process (the Windows app). |
| `STATION_RESOLVER_TOKEN` | (unset) | Sent as `X-Resolver-Token` when the resolver has `YTR_TOKEN` set. |
| `STATION_LANG` | `en` | Language of titles and shelves. |
| `STATION_REGION` | (from IP) | Two-letter region for charts and home, e.g. `AR`. |
| `STATION_WEB` | `web` next to the server | Folder of the web client it serves. |
| `STATION_YTDLP_CLIENTS` | `default,-tv_samsung,-tv,-tv_simply` | yt-dlp's YouTube clients (`player_client`); `none` lets yt-dlp choose. The TV clients are left out because their audio URLs are refused to anything but yt-dlp's own downloader. |
| `STATION_CLIENT_VERSION` | built in | WEB_REMIX client version sent to YouTube; bump it if YouTube starts refusing requests. |

The TV app stores its server address on the TV (Settings screen).

### Formerly Tunebox

Station was called Tunebox until v0.1.0. Deprecated compatibility, to be dropped later: the server still reads `TUNEBOX_*` when the matching `STATION_*` variable is unset (the compose file only reads `STATION_*` from `.env`, so rename those); the web client and the Windows app accept servers that report the old name; the web client moves its saved `tunebox:*` settings to `station:*`; the Windows app moves `%LOCALAPPDATA%\Tunebox` to `%LOCALAPPDATA%\Station` and renames `tunebox.json` to `station.json`; `windows/install.ps1` removes an old `Programs\Tunebox` install and its shortcuts (keeping its settings).

## Using it

- **Search**: songs, artists, albums and playlists. Playing a song starts its radio.
- **Album / playlist**: Play, Shuffle, or pick a track.
- **Artist**: top songs, albums, singles, related artists, and the artist's Radio.
- **Now playing**: cover, progress, shuffle the rest of the queue, repeat (off, all, one), and two tabs: Up next (the queue) and Album (the playing song's album; pick a track to play the album from there).
- When a list ends, Station carries on with a radio from the last track.
- **Windows**: keyboard media keys, the Windows volume overlay and Bluetooth headset buttons control playback. The tray icon has Play/Pause, Next and Previous. Space toggles play; arrow keys move like on the TV.

## Troubleshooting

| Problem | Fix |
|---|---|
| Songs do not play, Settings says yt-dlp is missing | Install yt-dlp (`winget install yt-dlp.yt-dlp`) or set `ytDlp` / `STATION_YTDLP`. |
| Songs stopped playing after working before | YouTube changed something. Update yt-dlp: `winget upgrade yt-dlp.yt-dlp` or `yt-dlp -U`. |
| Search and home fail with a 502 | YouTube refused the API call. Try again later, or set a newer `STATION_CLIENT_VERSION`. |
| The TV cannot connect | Check the PC's IP, that the server runs, and that Windows Firewall allows `station-server` on private networks. |
| The first song takes a few seconds | Normal: yt-dlp resolves it. The next track is resolved ahead, so it starts at once. |

## Development

```
cd server && dotnet test                     # server tests (parsers run against real captured responses)
cd client && npm install && npm test         # client tests
cd client && npm run dev                     # web client on Vite, proxying /api to a server on :7336
cd client && npm run build:tizen             # TV build + Chromium 63 compatibility guard
pwsh windows/publish.ps1                     # Windows bundle in dist-windows/
```

Run the server from source with `cd server && dotnet run --project Station.Server` (set `STATION_WEB=../client/dist` to also serve the web client).

When a YouTube response shape changes, capture a fresh response, put it gzipped in `server/Station.Server.Tests/Fixtures/`, and the parser tests show what broke.

## Layout

- `server/`: .NET 11 Native AOT server (`Station.Server`) and its tests.
- `client/`: TypeScript + Preact web client, one UI for Windows, TV and browsers. `shells/tizen/` packages it for TVs.
- `windows/`: the Windows app (WinForms + WebView2), `publish.ps1` and `install.ps1`.
- `docker/`: `Dockerfile` (web client + AOT server on a slim runtime image), `compose.yaml` (Station + yt-resolver).
- `.github/workflows/ci.yml`: tests, TV build, image build and smoke test; pushes the image from `main` and `v*` tags.
