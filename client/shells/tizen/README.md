# Tube for Samsung Tizen TV

This folder wraps the Tube web client as a Tizen TV app. One `.wgt` runs on Tizen 5.0 (2019 TVs, Chromium 63) and 5.5 (2020 TVs). The client code is the same as on the web; only the packaging lives here.

Files:

- `config.xml`: the Tizen app manifest (id, privileges, settings). Background support is on, so music keeps playing when you switch source.
- `index.html`: the page the TV loads: `webapis.js`, the app config and bundle version (written by assemble), then `boot.js`. Classic scripts only, because the app runs from `file://`.
- `boot.js`, `assemble-shell.mjs`, `wgt.mjs`: the shared TV shell, vendored from transit-ui (`node ../transit-ui/sync.mjs tube`); do not edit them here.
- `icon.png`: the app icon, vendored from transit-ui (`node ../transit-ui/sync.mjs tube`); do not edit it here.
- `assemble.mjs`: collects the built files into `dist-tizen/app/` and `dist-tizen/tv/` (the update bundle) and checks them for APIs that Tizen 5.0 (Chromium 63) lacks. The app's names come from `client/src/app-config.json`.
- `package.mjs`: signs the app into `dist-tizen/Tube.wgt` with your Tizen Studio certificate and can install and run it on a TV.
- `wgt.mjs` (`npm run wgt`): writes `dist-tizen/Tube.wgt` as an unsigned zip of `dist-tizen/app`, for Apps2Samsung, which signs with its own certificate (see the main [README](../../../README.md#samsung-tv)).

## Updates

The installed app is a thin shell: `index.html` + `boot.js` + a bundled copy of the UI. The UI itself updates from the Tube server.

- `npm run build:tizen` also writes `dist-tizen/tv/`: `app.js`, `app.css` and `manifest.json` (`version` = content hash of the two files, `built` = build time, `shellMin`, `files` with `size` and `sha256`, `fonts`). The Docker image runs it and serves that folder at `/tv/` (no-cache, CORS `*`; a TV app runs from `file://`).
- Launch: `boot.js` reads IndexedDB (`tube-ui`: `current` and `previous`) and starts the newest usable UI with no network wait: a cached one when it is newer than the bundled one, not marked bad and not needing a newer shell; else the bundled files. A cached UI is injected as inline `<style>` and `<script>` into the packaged document, so `webapis`/`tizen` keep working and the relative font `url()`s load the installed `fonts/`.
- Check: 5 s after the app starts (then every few hours) it fetches `/tv/manifest.json` (transit-ui `src/shell/shell.ts` and `src/shell/update.tsx`, vendored under `src/ui/transit/`; `src/ui/update.tsx` wires them to Tube's toast, keys and focus (Settings)). A newer version shows **Update available** (Update now / Later; Later hides it until the next launch). **Settings > TV app** shows `shell N · UI <version> (updated|bundled)` and has **Check for updates** and **Use bundled version**.
- Update now downloads both files, checks size and SHA-256 (size only where `crypto.subtle` is missing), stores them through `__transitShell.install()` (the old current becomes previous) and reloads.
- Rollback: a cached UI is on trial until the app calls `__transitShell.ready()` (first render). No ready within 10 s, or an uncaught error before it: the loader reloads, marks the version bad and starts the previous one (or the bundled one), and the app shows a toast. Automatic checks do not offer a bad version again; a manual check does.
- Reinstall needed: when `manifest.shellMin` is above the installed `SHELL_VERSION`, or the manifest lists a font the installed app lacks, the app says **A new TV app is needed** instead of offering the update.

When to bump: `SHELL_VERSION` in `boot.js` when `boot.js`, `index.html` or `config.xml` changes (that needs a reinstall anyway). `SHELL_MIN` in `assemble.mjs` only when the UI starts to depend on something a newer shell brings (a loader API, a privilege); raising it tells older installs to reinstall. Never raise it for ordinary UI changes.

Names: the loader keeps Tube's IndexedDB `tube-ui` and state key `tube.shell` (defaults derived from the app id in `app-config.json`); never change them once a TV has the app.

Tests: the loader, update logic and remote log are tested in transit-ui (`test/boot.test.mjs`, `test/shell.test.mjs`, `test/remote-log.test.mjs`, `test/assemble-shell.test.mjs`); `src/app-config.test.ts` pins the names installed TVs use.

Playback and updates: an update reloads the page, which stops the music (the prompt says the app restarts and focuses Later; it is held back only while a menu is open). The Windows bundle's server and `dotnet run` have no `/tv/` folder, so only the Docker server updates TVs.

## One-time setup

1. Install Tizen Studio. In its Package Manager, add **TV Extensions** and **Samsung Certificate Extension**.
2. Put the TV in Developer Mode (check Samsung's docs if your model differs):
   - Open the Apps screen.
   - Type `12345` on the remote.
   - Turn Developer mode On.
   - Enter the IP address of this PC.
   - Restart the TV.
3. In Tizen Studio, open Certificate Manager. Create a **Samsung** certificate profile. Sign in with a Samsung account. Add the DUID of every TV you want to install on (Certificate Manager can read it from a connected TV).
4. Make the CLI easy to find. Either add `<tizen-studio>\tools\ide\bin` to PATH, or set `TIZEN_STUDIO` to the install folder. The script also tries `C:\tizen-studio` and `~/tizen-studio`.

## Build

```
npm run build:tizen
```

This type-checks, builds one `app.js` and `app.css`, and assembles `dist-tizen/app/`. The build fails if the bundle uses an API Tizen 5.0 does not have.

## Package and install

```
npm run package:tizen -- --profile MyProfile --install 192.168.1.50 --run
```

- `--profile` is the Certificate Manager profile name. You can set `TIZEN_PROFILE` instead.
- `--install <tv-ip>` connects with `sdb`, then installs `Tube.wgt` on that TV.
- `--run` starts the app after the install.
- Without `--install`, you just get `dist-tizen/Tube.wgt`.

Run it once per TV (5.0 and 5.5 take the same `.wgt`).

## First start on the TV

The app asks for the Tube server's address. Type the IP of the computer running it (for example `192.168.1.20`); the port defaults to 7336. The address is remembered. Change it later in Settings.

## Remote

- Arrows move, Enter opens or plays, Back goes back.
- Play/Pause, Next, Previous, Fast-forward and Rewind keys control playback from any screen.
- On Now playing, left and right on the progress bar seek 10 seconds.
- Back on the first screen hides the app while music plays (it keeps playing), or exits when nothing plays.

## Notes

- The certificate only works on TVs whose DUIDs it lists. To add a TV, add its DUID and make a new certificate.
- An app installed in Developer Mode may stop working when the certificate expires. Package it again with a fresh certificate and reinstall.
- Debugging: the Tizen Studio "Web Inspector" opens Chrome DevTools for the app on the TV. The exact commands differ between Tizen versions; check Samsung's docs.
