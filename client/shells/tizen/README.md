# Tube for Samsung Tizen TV

This folder wraps the Tube web client as a Tizen TV app. One `.wgt` runs on Tizen 5.0 (2019 TVs, Chromium 63) and 5.5 (2020 TVs). The client code is the same as on the web; only the packaging lives here.

Files:

- `config.xml`: the Tizen app manifest (id, privileges, settings). Background support is on, so music keeps playing when you switch source.
- `index.html`: the page the TV loads. It uses classic scripts because the app runs from `file://`.
- `icon.png`: the app icon, vendored from transit-ui (`node ../transit-ui/sync.mjs station`; transit-ui still calls the app `station`); do not edit it here.
- `assemble.mjs`: collects the built files into `dist-tizen/app/` and checks them for APIs that Tizen 5.0 (Chromium 63) lacks.
- `package.mjs`: signs the app into `dist-tizen/Tube.wgt` and can install and run it on a TV.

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
