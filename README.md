# Tube

<p align="center"><img src="client/public/icons/icon-192.png" width="96" alt=""></p>
<p align="center"><img src="docs/screenshots/home.png" width="760" alt="Tube home: liked songs, your playlists and artists"></p>

[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![Platforms: Windows, Samsung TV, web](https://img.shields.io/badge/platform-Windows%20%7C%20Samsung%20TV%20%7C%20web-lightgrey)
![.NET 11](https://img.shields.io/badge/.NET-11-512bd4)
![Docker](https://img.shields.io/badge/server-Docker-2496ed)

Tube is a small, fast YouTube Music player for Windows, Samsung TVs (Tizen 5.0 and 5.5) and any browser. Search, browse home, albums, playlists and artists, and play with an endless radio after your pick, like YouTube Music does. No ads, no video.

A self-hosted server does all the YouTube work, so the TV app stays tiny (about 26 KB gzipped) and there is one place to fix when YouTube changes something. It works without an account. With an optional Google sign-in, Home and the Library tab show what you played lately, your liked songs, playlists, saved albums and artists.

> **Unofficial.** Tube is not affiliated with or endorsed by Google or YouTube. It uses unofficial YouTube Music web endpoints and [yt-dlp](https://github.com/yt-dlp/yt-dlp), which can break whenever YouTube changes things. You are responsible for following YouTube's terms of service. Meant for personal use on your own network.

**[What you get](#what-you-get)** · **[How it looks](#how-it-looks)** · **[Requirements](#requirements)** · **[Install](#install)** · **[Configuration](#configuration)** · **[Using it](#using-it)** · **[How it works](#how-it-works)** · **[Troubleshooting](#troubleshooting)** · **[Update](#update)** · **[Development](#development)** · **[License](#license)**

## What you get

- Search for songs, artists, albums and playlists. Playing a song starts its radio, and when a list ends Tube carries on with a radio from the last track.
- Album, playlist and artist pages (top songs, albums, singles, similar artists, artist radio). Now playing has Up next, Lyrics (when available), Album and Artist tabs.
- Optional Google sign-in (OAuth device flow, YouTube Data API): liked songs, your playlists, like, dislike, add to playlist, create a private playlist, save albums to your library. Song rows show a heart when you liked a song and a list mark when it is in one of your playlists; artist pages list your liked songs by that artist.
- The same interface on a Samsung TV (remote friendly, updates itself from your server), in a Windows app (media keys, tray icon, low consumption mode for gaming) and in any browser, installable to a phone's home screen.
- Optional PIN lock shared with the other apps of [the transit family](#the-transit-family).

## How it looks

Real screenshots of the web client (the Windows app and the TV app show the same interface), signed in to a Google account.

| | |
| --- | --- |
| ![Search results](docs/screenshots/search.png) | ![Album](docs/screenshots/album.png) |
| Search: songs, artists, albums, playlists | An album with Play and Shuffle |
| ![Artist](docs/screenshots/artist.png) | ![Playlist](docs/screenshots/playlist.png) |
| An artist with Albums, Singles & EPs, Top songs and Similar tabs | One of your playlists |
| ![Library](docs/screenshots/library.png) | ![Now playing](docs/screenshots/now-playing.png) |
| Library: your liked songs | Now playing with the Up next, Lyrics, Album and Artist tabs |

Settings (account, server address, low consumption, TV app updates) and the TV view at 1920x1080:

![Settings](docs/screenshots/settings.png)

![TV home](docs/screenshots/tv-home.png)

![TV now playing](docs/screenshots/tv-now-playing.png)

The pictures can be regenerated with `docs/capture.mjs` (see the header of that file).

## Requirements

- **Server:** Docker with Compose, on a machine that stays on. It runs two containers: Tube and [yt-resolver](https://github.com/lucaslobasso/yt-resolver), a separate repo that resolves audio with yt-dlp. **Audio needs yt-resolver**; without it browsing works but songs do not play.
- **Windows app:** Windows 10 or 11, the .NET 11 Desktop Runtime and WebView2 (WebView2 ships with Windows 11). Building it needs the .NET 11 SDK and PowerShell 7.
- **Samsung TV:** Tizen 5.0 or newer with Developer Mode on, and a PC with [Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung) (or Tizen Studio) and Node.js 22 to build the package.
- **Browser:** any current one.

## Install

### Server (Docker)

Both images are prebuilt on the GitHub Container Registry: `ghcr.io/lucaslobasso/tube` and `ghcr.io/lucaslobasso/yt-resolver` (`latest` from `main`, plus a version tag for each `v*` release; linux/amd64). Clone Tube for the compose file:

```
git clone https://github.com/lucaslobasso/tube
```

Optionally create `tube/docker/.env` (set only what you need):

```
# Two-letter region for home and charts. Empty: YouTube decides from your IP.
TUBE_REGION=US
TUBE_LANG=en
# Optional Google sign-in, see "YouTube account" below.
# TUBE_GOOGLE_CLIENT_ID=
# TUBE_GOOGLE_CLIENT_SECRET=
```

Start it:

```
cd tube
docker compose -f docker/compose.yaml pull
docker compose -f docker/compose.yaml up -d
```

**Build Tube from source instead** (any architecture): `docker compose -f docker/compose.yaml up -d --build`. To build yt-resolver too, see its [README](https://github.com/lucaslobasso/yt-resolver#docker-recommended).

Open `http://<server>:7336/` in a browser to check it. The compose file keeps the sign-in in `docker/data/` and PIN users in `docker/transit/` (change them with `TUBE_DATA_DIR` and `TRANSIT_DIR`).

Already run yt-resolver for another app? Remove the `yt-resolver` service and the `depends_on` block from `docker/compose.yaml`, and set `TUBE_RESOLVER_URL` on the `tube` service to that instance.


### Samsung TV

Tube is not in the Samsung store. You sideload it once; after that it updates itself from your Tube server (when that server is the Docker image).

1. Put the TV in Developer Mode: open **Apps**, type `12345` on the remote, turn **Developer mode** on, enter the IP address of the PC that will run Apps2Samsung as the host PC, then restart the TV.
2. Build the package:

   ```
   cd client
   npm ci
   npm run wgt      # writes client/dist-tizen/Tube.wgt (unsigned)
   ```

   If the server has the PIN lock on, build with `TRANSIT_DEVICE_KEY=<key> npm run wgt` so the TV skips the PIN (see [PIN lock](#pin-lock)).
3. Open Apps2Samsung, pick the TV, choose a custom `.wgt` and select `client/dist-tizen/Tube.wgt`. Keep the default certificate and install.
4. Open Tube on the TV and type your server's address (host and port, for example `192.168.1.20:7336`).

"Author certificate not match" means an older build signed with another certificate is installed: uninstall it first, then install again. To sign with your own Tizen Studio certificate instead (`npm run package:tizen`), see [client/shells/tizen/README.md](client/shells/tizen/README.md).

**Smart Hub tiles (optional).** With the home bar's focus on Tube, the TV can show tiles ("Jump back in": what you played lately; "Your playlists": your account's playlists, when signed in) that start playback and open Now playing. Build the package with the address the TV uses to reach the server (the PC's LAN IP, not `localhost`):

   ```
   TRANSIT_PREVIEW_URL=http://192.168.1.20:7336/tv/preview.json npm run wgt
   ```

   (with the PIN lock on, add `TRANSIT_DEVICE_KEY=<key>`; the key goes into the preview URL as `?k=`, so keep that `.wgt` on your LAN). Reinstall the `.wgt` once, play something, and allow about 10 minutes for the TV to fetch the tiles. Tube remembers the last 30 albums, playlists, artists and songs you started (`recent.json` in `TUBE_DATA`, one list per PIN user, the TV's device key sees all of them). Samsung documents Smart Hub Preview for 2016 to 2021 TVs; whether a sideloaded app gets the tiles is not verified yet.

The TV app has not been verified on every model. Expect rough edges and please report them.

### Windows

1. Start the server (above).
2. Build and install: `pwsh windows/publish.ps1; pwsh windows/install.ps1`. It installs to `%LOCALAPPDATA%\Programs\Tube` with a Start menu shortcut. Add `-DesktopShortcut` for a desktop one, or `-Uninstall` to remove it. With the PIN lock on, the key comes from `-DeviceKey <key>`, else the `TRANSIT_DEVICE_KEY` environment variable, else `-EnvFile <path>` (a `.env` file that holds `TRANSIT_DEVICE_KEY`, such as the one next to your compose file). It is only written when `tube.json` has no key yet; it is never printed. Alternatively unzip `dist-windows\Tube-<version>-win-x64.zip` anywhere.
3. Run Tube. It loads the web client from the server; if the server is not reachable it shows a page with a Retry button.

The Windows app is only a client: it never starts a server. It uses `http://localhost:7336` unless `tube.json` says otherwise (see [Configuration](#configuration)).

### Browser, phone, PWA

Open `http://<server>:7336/`. The server serves the same web client. On a phone, use "Add to Home screen" for a full-screen app.

## Configuration

### Server environment variables

Set them on the `tube` service in `docker/compose.yaml` or in `docker/.env`. Rows marked "compose only" are read by the compose file, not by the server.

| Variable | Default | Meaning |
| --- | --- | --- |
| `TUBE_PORT` | `7336` | Port to listen on (all interfaces). In compose it is also the published host port. |
| `TUBE_RESOLVER_URL` | (unset) | Base URL of yt-resolver, e.g. `http://yt-resolver:7340`. Compose sets it. Unset: `/api/stream` and `/api/prepare` answer 503 and `/api/info` reports no extractor (browsing and the account still work). |
| `TUBE_RESOLVER_TOKEN` | (unset) | Sent as `X-Resolver-Token`. Compose fills it from `YTR_TOKEN`. |
| `TUBE_LANG` | `en` | Language of titles and shelves. |
| `TUBE_REGION` | (from IP) | Two-letter region for charts and home, e.g. `AR`. |
| `TUBE_WEB` | `web` next to the server | Folder of the web client it serves (the image sets `/app/web`). |
| `TUBE_CLIENT_VERSION` | built in | WEB_REMIX client version sent to YouTube. Set a newer one if YouTube starts refusing requests. |
| `TUBE_GOOGLE_CLIENT_ID`, `TUBE_GOOGLE_CLIENT_SECRET` | (unset) | Google OAuth client ("TVs and Limited Input devices"). Both set: Settings offers Google sign-in. |
| `TUBE_TV_CLIENT_VERSION` | built in | YouTube TV client version used for saved albums only. Set a newer one if saving albums stops working. |
| `TUBE_DATA` | `<app dir>/data` (image: `/data`) | Writable folder for the sign-in (`google.json`). |
| `TUBE_DATA_DIR` | `./data` | Compose only: host folder mounted at `/data`. |
| `TRANSIT_DIR` | `./transit` | Compose only: host folder mounted at `/transit`. |
| `TRANSIT_SECRET` | (unset) | Turns the PIN lock on (see [PIN lock](#pin-lock)). |
| `TRANSIT_DEVICE_KEY` | (unset) | Key that lets the TV and Windows apps skip the PIN. |
| `TRANSIT_USERS` | `/transit/users.json` | Where PIN users are stored. |
| `YTR_PORT` | `7340` | Compose only: published port of yt-resolver. |
| `YTR_TOKEN` | (unset) | Compose only: optional shared secret between Tube and yt-resolver. |
| `YTR_UPDATE_YTDLP` | `1` | Compose only: update yt-dlp each time yt-resolver starts. `0` keeps the image's version. |

### Windows app: `tube.json`

Next to `Tube.exe` (comments allowed).

| Key | Default | Meaning |
| --- | --- | --- |
| `server` | `""` | Address of the Tube server, e.g. `"http://192.168.1.20:7336"`. Empty: `http://localhost:7336`. |
| `closeToTray` | `false` | Closing the window keeps the music playing in the tray. |
| `deviceKey` | `""` | PIN lock: the server's `TRANSIT_DEVICE_KEY`. Sent as `X-Transit-Device` to your server only, so the app skips the PIN. `install.ps1 -DeviceKey <key>` writes it (it also reads the `TRANSIT_DEVICE_KEY` environment variable, or `-EnvFile <path>`). |
| `lowConsumption` | `false` | Low consumption mode (below). The file is watched, so editing it switches the mode live. The tray menu and the Settings screen write it too. |
| `discordClientId` | `""` | Discord Rich Presence (below): the Application ID. Empty: off. Read at start, so restart Tube after changing it. |

The TV app stores its server address on the TV (Settings screen). The web client stores its settings in the browser.

**Low consumption** (Settings screen, the tray menu or `lowConsumption`): for gaming while music plays. Audio comes from the smallest AAC stream (about 48 kbps), artwork is requested at half size, the next track is not preloaded and screens you left are unmounted. In the Windows app, WebView2 is also asked to trim memory while the window is minimized or hidden (the music keeps playing). It applies from the next track. The web setting is stored per browser; in the Windows app `tube.json` wins. It needs a yt-resolver that supports `q=low`.

**Discord**: the Windows app can show "Listening to Tube" (song, artist, cover, progress) on your Discord profile. Create an application named `Tube` at [discord.com/developers/applications](https://discord.com/developers/applications), put its Application ID (public, not a secret) in `discordClientId` and restart Tube. It only works in the Windows app, with the Discord desktop app on the same PC, and it clears when you pause or quit. Tube hands the song to the local Discord app, which shows it to whoever can see your activity (Discord's activity privacy settings apply).

### YouTube account

Optional. Sign-in is Google OAuth with the official YouTube Data API: you sign in once with a code, and it lasts until you revoke it (no cookies to export). The account lives on the server and every app shares it; the apps never see the tokens.

One-time Google Cloud setup (about 5 minutes):

Every installation uses its own Google Cloud project, so you create the OAuth client yourself (it is free, and nothing is shared with anyone else):

1. Go to [console.cloud.google.com](https://console.cloud.google.com), create a project (any name) and, under **APIs & Services, Library**, enable **YouTube Data API v3**.
2. **APIs & Services, OAuth consent screen** (Google Auth platform in newer consoles): choose **External**, fill in the app name (for example "Tube") and your email as support and developer contact, and add yourself as a test user. Then **Publish app** so it is *In production*. Left in Testing, Google expires the sign-in every 7 days. An unverified app is fine for personal use: at sign-in you click through a "Google hasn't verified this app" warning once.
3. **APIs & Services, Credentials, Create credentials, OAuth client ID**, application type **TVs and Limited Input devices**. Copy the client ID and the client secret into `TUBE_GOOGLE_CLIENT_ID` and `TUBE_GOOGLE_CLIENT_SECRET` (in `docker/.env`) and restart Tube: `docker compose -f docker/compose.yaml up -d`.

Then in any app open Settings, Account, **Sign in with Google**, go to the address shown on your phone or computer and type the code. The refresh token is stored in `TUBE_DATA` (Docker: `docker/data/`, or `TUBE_DATA_DIR`).

Signed in: Home shows only your data (Recently played, your playlists with Liked music first, saved albums, the artists of your liked songs, most liked first), a **Library** tab has liked songs, playlists, saved albums and artists, private playlists open like any other, and Now playing and each track's menu (the `⋮` button, or Right from a row) have Like, Dislike and Add to playlist (pick one or create a private one). With sign-in configured but nobody signed in, Home shows a sign-in prompt instead of anonymous recommendations. The official API does not give saved albums, playlists of others you saved, or history. Saved albums (the album page's Save button, Library, Home) therefore use YouTube Music's internal API as YouTube's TV client, the only one that still accepts these sign-in tokens (since August 2025 the website's client refuses them); if YouTube refuses it, the Save button just does not show and the rest keeps working. "Recently played" is Tube's own list of what you started. Liked songs are your liked videos in the Music category. Audio is always fetched anonymously. Quota is 10,000 units per day per Google project (a like or add costs 50, a page of a list 1), far more than one household uses.

If you revoke access in your Google account, Settings says "Sign-in expired": sign in again there.

### PIN lock

Optional, shared with the other [transit family](#the-transit-family) apps. It is off until the server has `TRANSIT_SECRET`, and not required while there are no users. Once on, every browser signs in with a per-user 4 to 8 digit PIN. Users live in one `users.json` on the `/transit` volume, and the same file can serve every app.

- Add the first user: `printf '1234\n' | docker exec -i tube /app/tube-server --transit-set-pin <name>`, or from Settings, Users. Settings, Account signs out.
- Skip the PIN on the TV and Windows apps with the device key: `TRANSIT_DEVICE_KEY=<key> npm run wgt` in `client/` (then reinstall the `.wgt` once) and `deviceKey` in `tube.json`. TV images and audio use a 12 hour `?tt=` media token instead of a header.
- Always open: `/healthz`, `/tv/` (the TV update bundle), `/api/log`, the static page and `/api/auth/{state,users,login}`. Google sign-in needs no public callback (the server polls Google), so nothing else is open.

Security: anyone who can reach the server (and gets past the PIN lock, if on) can use the signed-in account: browse the library, like, add to playlists. Keep it on your LAN or behind a VPN. Requests that change the account need a JSON body and must come from the server's own page, the TV app or a local dev server.

## Using it

- **Search**: songs, artists, albums and playlists. Playing a song starts its radio.
- **Album or playlist**: Play, Shuffle, or pick a track. Signed in, albums have Save (to your YouTube Music library).
- **Artist**: top songs, albums, singles, similar artists, and the artist's radio. Signed in: your liked songs by the artist.
- **Now playing**: cover, progress, volume, shuffle the rest of the queue, repeat (off, all, one), and tabs for Up next, Lyrics, Album and Artist. Signed in: Add to playlist, Dislike, Like. The player bar hides while Now playing is open.
- **Player bar**: signed in, Add to playlist left of Previous and Like right of Next.
- **Library** (signed in): liked songs (Play, Shuffle, or the whole list), your playlists, saved albums and artists.
- **Windows**: media keys, the Windows volume overlay and Bluetooth headset buttons control playback. The tray icon has Play/Pause, Next and Previous. Space toggles play; arrow keys move focus like on the TV.
- **TV**: arrows move, Enter opens or plays, Back goes back; the media keys work from any screen.

## How it works

```
 Windows app (WebView2) ─┐
 Samsung TV app ─────────┼──>  Tube server (Docker, :7336) ──>  YouTube Music (search, pages)
 any browser ────────────┘                                 ──>  yt-resolver (yt-dlp) ──> audio stream
                                                           ──>  YouTube Data API (only when signed in)
```

The apps never talk to YouTube directly. The server reads search results and pages from YouTube Music's web API, asks yt-resolver (which runs yt-dlp) for each song's audio and streams it (AAC) with album art to the apps. Images go through the server because browsers loading many tiles straight from Google's CDN get part of the burst refused. The player resolves the next track ahead of time, so skipping is instant; only the first play waits a couple of seconds.

The TV app is a small loader plus a copy of the interface. The Docker image also carries the current interface at `/tv/`; after you deploy a new image the TV shows **Update available** (Update now / Later) a few seconds after launch, or use Settings, TV app, Check for updates. Updating downloads the interface, checks it against the server's checksums, stores it on the TV and restarts the app, so the music stops (Later is focused first, so a stray Enter does not interrupt a song). If an update does not render within 10 seconds, the app goes back to the previous version. Settings, TV app, Use bundled version drops downloaded updates. Reinstall the `.wgt` when the app says **A new TV app is needed**. `dotnet run` serves no `/tv/` folder, so only the Docker server updates TVs.

## Troubleshooting

| Problem | Fix |
| --- | --- |
| Songs do not play, Settings says there is no resolver | The server has no yt-resolver: run it (compose does) and set `TUBE_RESOLVER_URL`. |
| Songs stopped playing after working before | YouTube changed something. Update yt-dlp: `docker restart yt-resolver` (it updates on start). |
| Search and home fail with a 502 | YouTube refused the API call. Try again later, or set a newer `TUBE_CLIENT_VERSION`. |
| The TV cannot connect | Check the server's IP, that the containers run, and that the firewall allows port 7336. |
| Saving albums fails, no Save button on albums | YouTube refused its TV client (the only one that takes the sign-in for saved albums). Try a newer `TUBE_TV_CLIENT_VERSION`; everything else keeps working. |
| "Sign-in expired" | Google refused the saved sign-in (access revoked, or the Cloud app is still in Testing: 7-day limit). Sign in again in Settings, Account, and publish the app to production to stop it recurring. |
| The first song takes a few seconds | Normal: yt-resolver resolves it. The next track is resolved ahead, so it starts at once. |
| TV playback problems | The TV sends its errors to the server log: `docker logs tube \| grep tvlog`. The endpoint has no login (like the rest of the API) and is capped in size and rate. |
| TV update does not start | The app restarts on the previous version and says so, and does not offer that version again on its own (a manual check does). |

## Update

```
cd tube && git pull
docker compose -f docker/compose.yaml pull
docker compose -f docker/compose.yaml up -d
```

That updates yt-resolver too (built from source: `up -d --build` instead). Reinstall the Windows app with `pwsh windows/publish.ps1; pwsh windows/install.ps1` (your `tube.json` is kept). TVs update themselves; see [How it works](#how-it-works).

**Coming from Station or Tunebox.** Tube was called Station until v0.1.0, and Tunebox before that. These shims still migrate old data and will be dropped later:

- Server `TUBE_*` variables fall back to `STATION_*`, then `TUNEBOX_*`, but compose reads only `TUBE_*` from `.env`, so rename those.
- The web client moves saved `station:*` and `tunebox:*` settings to `tube:*`, and the clients accept servers that still report the name `station` or `tunebox`.
- Windows: `windows/install.ps1` stops the old app, copies its settings (`station.json` or `tunebox.json` becomes `tube.json`), moves `%LOCALAPPDATA%\Station` (or `\Tunebox`) to `%LOCALAPPDATA%\Tube`, and removes the old install and shortcuts.

## Uninstall

- Server: `docker compose -f docker/compose.yaml down`. Delete `docker/data/` and `docker/transit/` to remove the sign-in and PIN users. To revoke the Google sign-in, use Settings, Account, Sign out first, or remove access in your Google account.
- Windows: `pwsh windows/install.ps1 -Uninstall`. Settings and cache in `%LOCALAPPDATA%\Tube` are kept; delete that folder to remove them.
- TV: delete the app from the TV's Apps screen.

## Development

```
cd server && dotnet test                     # server tests (parsers run against real captured responses)
cd client && npm ci && npm test              # client tests
cd client && npm run typecheck               # TypeScript
cd client && npm run dev                     # web client on Vite, proxying /api to a server on :7336
cd client && npm run build:tizen             # TV build + Chromium 63 compatibility guard
cd client && npm run transit:verify          # vendored design-system files unchanged
pwsh windows/publish.ps1                     # Windows app in dist-windows/
```

Run the server from source with `cd server && dotnet run --project Tube.Server` (set `TUBE_WEB=../client/dist` to also serve the web client). Audio needs a yt-resolver: run the compose `yt-resolver` service with its port published (`YTR_PORT`, default 7340) and set `TUBE_RESOLVER_URL=http://localhost:7340`.

When a YouTube response shape changes, capture a fresh response, put it gzipped in `server/Tube.Server.Tests/Fixtures/`, and the parser tests show what broke.

CI (`.github/workflows/ci.yml`) runs server and client tests, the TV build, and builds and smoke-tests the image (without the sidecar, so no audio there). It pushes the image from `main` and `v*` tags. See [CLAUDE.md](CLAUDE.md) for the contributor and agent guide.

Layout:

- `server/`: .NET 11 Native AOT server (`Tube.Server`) and its tests.
- `client/`: TypeScript and Preact web client, one UI for Windows, TV and browsers. `shells/tizen/` packages it for TVs.
- `windows/`: the Windows app (WinForms and WebView2), `publish.ps1` and `install.ps1`.
- `docker/`: `Dockerfile` (web client and AOT server on a slim runtime image) and `compose.yaml` (Tube and yt-resolver).

## Status and limits

- Early software (v0.2.0). The Windows app and web client are the most tested. The TV app has not been verified on every Tizen model.
- Depends on unofficial YouTube Music endpoints and yt-dlp, so it can break at any time and may need an update.
- Unfiltered search results are not parsed (filtered searches are).
- The signed-in library has no history from YouTube (not in the official API); Recently played is Tube's own. Saved albums depend on YouTube's TV client accepting the sign-in, which YouTube may stop at any time.
- Audio is always anonymous and AAC only. No video.
- Not a hardened public service: the API is open on your network unless you turn on the PIN lock.

## The transit family

Four self-hosted apps that share one look ([transit-ui](https://github.com/lucaslobasso/transit-ui)), one PIN gate and the same
clients: a Samsung TV (Tizen) app, a Windows app and the browser.

| App | What it plays | Port |
| --- | --- | --- |
| [Terminal](https://github.com/lucaslobasso/terminal) | Series, anime and movies from Jellyfin | 7335 |
| [Tube](https://github.com/lucaslobasso/tube) | YouTube Music | 7336 |
| [Line](https://github.com/lucaslobasso/line) | Manga (Suwayomi sources) and PDF/EPUB/CBZ books | 7337 |
| [Route](https://github.com/lucaslobasso/route) | Your own folders: raw files and a player | 7338 |

## License

MIT, see [LICENSE](LICENSE). Bundles Fira Code (SIL Open Font License 1.1, see `client/src/ui/transit/fonts/OFL.txt`).
