# MusicSync

**English** | [Polski](README.pl.md)

A self-hosted personal tool for downloading music from Spotify on a Windows PC (`MusicSync.PcServer`) and automatically saving ready-to-play MP3 files to an Android phone (`MusicSync.AndroidApp`) under `Music/MusicSync/{folder}` via `MediaStore` — ready for offline playback in your car via Android Auto.

## 5-Minute Install

You need a Windows 10 or 11 PC and an Android 10+ phone **on the same Wi-Fi network**. No console commands are required.

### PC

1. Open the **Releases** page of this repository and download the latest **`MusicSync-Server-Setup.exe`**.
2. Run the downloaded file. Windows may show a blue **“Windows protected your PC”** SmartScreen dialog because the installer does not have a paid code-signing certificate. Click **More info**, verify that the app name is `MusicSync-Server-Setup.exe`, and click **Run anyway**.
3. Allow changes to your device (administrator prompt). Setup is needed only once: it adds MusicSync to the Start menu and opens Windows Firewall rules limited to your local network.
4. Keep **“Start MusicSync Server when signing in to Windows”** checked and click **Install**.
5. After installation finishes, the **MusicSync — Configuration** window opens with an **Access key** already generated. Leave this window open.

![MusicSync configuration window on PC](docs/images/pc-configuration-window-en.png)

The server runs in the background as a **MusicSync Server** icon in the system tray (next to the clock). You can reopen the settings window anytime from the tray menu: **Configuration…**. On first startup, the server automatically downloads the music download tools (`yt-dlp`, `FFmpeg`, `spotDL`), which can take a few minutes.

### Phone

1. On the same **Releases** page, download **`MusicSync.apk`** on your phone and open it. Android will ask for permission to install apps from your browser or file manager — allow it and install.
2. Open MusicSync and switch to the **Settings** tab (at the bottom).
3. Tap **Find computer on the network**. After a few seconds, your PC's name and address appear. Tap it: the server address is filled in automatically and focus moves to the key box.
4. Enter the **Access key** from the PC configuration window (uppercase letters and digits including hyphens) or tap **Scan QR code** and scan the QR code from that window, then tap **Save**. Generated keys avoid ambiguous characters (`0`, `O`, `1`, `I`).
5. Tap **Test connection**. A confirmation message means everything is ready.

![MusicSync phone settings screen](docs/images/phone-settings-find-computer-en.png)

Now open Spotify, pick a playlist, album, or track → **Share → MusicSync**. Tracks are downloaded on your PC and transferred automatically to your phone.

**Phone cannot find your PC?** Make sure both devices are on the same Wi-Fi network (not a guest network), your PC is powered on, and the MusicSync Server tray icon is running. More troubleshooting and manual / Tailscale setup: [`docs/SETUP_XIAOMI.md`](docs/SETUP_XIAOMI.md#32-the-phone-cannot-find-the-computer). On Xiaomi phones, also enable Autostart and **No restrictions** battery mode ([Section 2](docs/SETUP_XIAOMI.md#2-xiaomi-settings-hyperos--miui--background-work)) so downloads are not interrupted when the screen turns off.

The rest of this file is for advanced users: portable ZIP installation, building from source, and configuration reference.

## How It Works

1. On your phone in Spotify, tap **Share → MusicSync** (or paste a playlist, album, or track link on the **Add playlist** tab).
2. The phone sends an HTTP job request (`POST /api/jobs`) to your PC server over local LAN or Tailscale.
3. The PC server downloads and converts tracks to tagged MP3s, and once ready the phone downloads each file, verifies its SHA-256 checksum, and saves it via `MediaStore` into `Music/MusicSync/{folder}` with automatic deduplication.
4. **Playlists** stay synced ("live"): audio files are stored once in the shared library folder `Music/MusicSync/All`, while each playlist is a `Music/MusicSync/<Name>.m3u8` file. Tapping **Update playlists** fetches only newly added tracks and rewrites `.m3u8`; tracks removed from Spotify are dropped from `.m3u8` while staying in `All`. Details: [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md#playlist-updates-all-library-and-m3u8-files); players supporting `.m3u8`: [`docs/SETUP_XIAOMI.md`](docs/SETUP_XIAOMI.md).
5. **Built-in player**: the **Player** tab (startup screen) lists playlists, recently played items, and search; plays offline in the background with media notification and lock-screen controls; lets you switch audio output (speaker, wired headphones, Bluetooth); and works in cars via **Android Auto** (after enabling Unknown Sources in Android Auto developer settings). No external player is required, though `.m3u8` files still work in external players. Details: [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md#player-media3-android-auto-audio-output); car setup: [`docs/SETUP_XIAOMI.md`](docs/SETUP_XIAOMI.md#44-android-auto).
6. **Tools auto-update**: the PC server updates `yt-dlp` and `spotDL` automatically once every 24 hours (`Tools:AutoUpdate`), waiting for active download jobs to finish. Manual updates triggered from the phone remain supported without duplicate runs.

## Requirements

### PC Server (`MusicSync.PcServer`)
- **OS:** Windows (the release `PcServer-win-x64.zip` package is self-contained and requires no separate .NET Runtime), or an always-on Linux computer with Docker as a home server for the whole family — see [`docs/HOME_SERVER.md`](docs/HOME_SERVER.md).
- **Building from source:** .NET SDK matching [`global.json`](global.json) (`10.0.401`).
- **Engine 1 (`spotDl`, default):**
  - [`spotdl`](https://github.com/spotDL/spotify-downloader), `yt-dlp`, and `FFmpeg`. On Windows the server automatically downloads missing tools on startup (`Tools:DownloadMissingOnStartup`, standalone `spotdl.exe` without Python) into `tools/` next to the executable or `%LOCALAPPDATA%\MusicSync\tools` when the program directory is read-only (e.g. `Program Files`),
  - alternatively, provide your own Python 3.10+ (`pip install spotdl`) plus `yt-dlp` and `FFmpeg` in `PATH` (or `tools/yt-dlp.exe` and `tools/ffmpeg/bin/ffmpeg.exe`).
  - `GET /api/health` reports `spotDlAvailable: true` only when all three tools (`yt-dlp`, `ffmpeg`, `spotdl`) are available.
  - On Windows the server runs `yt-dlp -U` and `pip install -U spotdl` once every 24 hours (`Tools:AutoUpdate`, default 24 h, first attempt 5 min after startup), waiting for active downloads; status is logged and exposed via `GET /api/tools/update/status`.
- **Engine 2 (`spotifyDirect`, optional):**
  - a local `librespot`-based client such as Zotify (`SpotifyDirect:ExecutablePath`) and a credentials file (`SpotifyDirect:CredentialsPath`).

### Android App (`MusicSync.AndroidApp`)
- Android phone with **Android 10+** (API 29+, `SupportedOSPlatformVersion=29.0`).
- Installed `MusicSync.apk` (from GitHub Releases or built from `net10.0-android`).
- Detailed Xiaomi (HyperOS/MIUI), LAN/Tailscale, and Android Auto player instructions: [`docs/SETUP_XIAOMI.md`](docs/SETUP_XIAOMI.md).

## For Advanced Users: ZIP Package and Building from Source

The standard setup uses `MusicSync-Server-Setup.exe` from [5-Minute Install](#5-minute-install). The options below are for users who prefer a portable folder without an installer or want to build from source. The installed app stores settings in `%APPDATA%\MusicSync\appsettings.Local.json` and downloaded tools in `%LOCALAPPDATA%\MusicSync\tools`; portable builds keep tools in `tools/` next to the binary when writable.

### Option A: Prebuilt Release from GitHub Releases (`PcServer-win-x64.zip`)

1. Download `PcServer-win-x64.zip` and `MusicSync.apk` from the repository **Releases** page.
2. Extract `PcServer-win-x64.zip` to a folder on your PC (e.g. `C:\MusicSync`).
3. Create `appsettings.Local.json` in that folder (see example below) with a long random `Server:ApiKey` and `Server:Port`.
4. Ensure `spotdl`, `yt-dlp`, and `ffmpeg` are on `PATH` (or in `tools/` next to `MusicSync.PcServer.exe`).
5. Run `.\MusicSync.PcServer.exe` in PowerShell.

### Option B: Run or Publish from Source

```powershell
# Run directly from source (appsettings.Local.json in src/MusicSync.PcServer/)
dotnet run --project src/MusicSync.PcServer

# Or publish to a standalone folder:
dotnet publish src/MusicSync.PcServer/MusicSync.PcServer.csproj -c Release -r win-x64 --self-contained -o C:\MusicSync
```

Copy or create `appsettings.Local.json` next to `MusicSync.PcServer.exe`, then start the server:

```powershell
Set-Location C:\MusicSync
.\MusicSync.PcServer.exe
```

### Verifying the Server

```powershell
# 1. Public engine availability check (no X-Api-Key header)
Invoke-RestMethod -Uri "http://127.0.0.1:5222/api/health"

# 2. Verify X-Api-Key auth (missing key returns 401; valid key with random GUID returns 404)
Invoke-WebRequest -Uri "http://127.0.0.1:5222/api/jobs/00000000-0000-0000-0000-000000000001" `
  -Headers @{ "X-Api-Key" = "enter-a-long-random-key-min-32-chars" }
```

## Example `appsettings.Local.json`

`appsettings.Local.json` is gitignored (`.gitignore`) and overrides `appsettings.json` (`AddLocalMusicSyncSettings`). **Without a non-empty `Server:ApiKey`, the server refuses to start.**

<!-- config:appsettings.Local.json -->
```json
{
  "Server": {
    "ApiKey": "enter-a-long-random-key-min-32-chars",
    "Port": 5222,
    "WorkDirectory": "downloads",
    "EngineProbeTimeoutSeconds": 10
  },
  "SpotDl": {
    "OutputTemplate": "{artist} - {title}.{output-ext}"
  },
  "SpotifyDirect": {
    "ExecutablePath": "",
    "CredentialsPath": "",
    "MinDelaySeconds": 3.0,
    "MaxDelaySeconds": 8.0
  },
  "Tools": {
    "ToolsDirectory": "tools",
    "SearchPath": true,
    "AutoUpdate": {
      "Enabled": true,
      "IntervalMinutes": 1440,
      "StartupDelayMinutes": 5
    }
  }
}
```

Key settings:
- `Server:ApiKey` — required shared secret sent by the phone in the `X-Api-Key` header.
- `Server:Port` — when set (e.g. `5222`), Kestrel listens on `http://0.0.0.0:5222` so phones over LAN or Tailscale can connect. When omitted, it falls back to `Properties/launchSettings.json` (`http://localhost:5222`).
- `Server:WorkDirectory` — PC job working directory (default `downloads/` next to the executable).
- `SpotDl` — optional explicit `ExecutablePath` and `FfmpegPath` overriding auto-detection from `tools/` and `PATH`.
- `Tools:AutoUpdate` — automatic `yt-dlp` and `spotDL` updates: `Enabled` (default `true`), `IntervalMinutes` (default `1440` = 24 h), and `StartupDelayMinutes` (default `5`). Non-positive `IntervalMinutes` or negative `StartupDelayMinutes` fail startup validation. `Enabled: false` disables only the background schedule while keeping manual `POST /api/tools/update` working.
- `SpotifyDirect` — configuration for the optional second engine.

## Engine Comparison (`spotDl` vs `spotifyDirect`)

| Feature | Engine 1: `spotDl` (default) | Engine 2: `spotifyDirect` |
| --- | --- | --- |
| Audio source | Spotify metadata, audio from YouTube via `yt-dlp` + `FFmpeg` MP3 conversion (ID3 tagged) | Direct stream via a `librespot`-based client (e.g. Zotify) |
| Required setup | `spotdl`, `yt-dlp`, `ffmpeg` in `tools/` or `PATH` | Valid `SpotifyDirect:ExecutablePath` and existing `SpotifyDirect:CredentialsPath` in `appsettings.Local.json` |
| Rate limiting | Handled by spotDL / yt-dlp | Built-in `RateLimiter`: sequential downloads with randomized `MinDelaySeconds`–`MaxDelaySeconds` delay (default `3–8 s`) |
| Availability | Always available as default (`spotDlAvailable` in `GET /api/health`) | Toggle enabled when `GET /api/health` returns `"spotifyDirectAvailable": true` |

## Music Sourcing and Legal Notice

- **Music sourcing:** Engine 1 (`spotDl`, default) reads track metadata from Spotify and searches **YouTube** for matching audio (`yt-dlp` + `FFmpeg`), avoiding direct audio downloads from Spotify. Engine 2 (`spotifyDirect`, optional, e.g. Zotify / `librespot`) downloads directly from the user's own Spotify account, which Spotify's Terms of Service may forbid and which can result in account restrictions.
- **Intended use and non-affiliation:** MusicSync is intended strictly for personal use with music you have the legal right to download or back up. MusicSync is not affiliated with, endorsed by, or sponsored by Spotify or YouTube.
- **User responsibility:** Users are responsible for their actions and potential legal consequences. This project does not support unauthorized downloading of copyrighted material and takes no responsibility for user actions.

## Tests and CI Releases

Running all .NET test suites (no Android APK build required):

```powershell
dotnet test tests/MusicSync.Shared.Tests
dotnet test tests/MusicSync.PcServer.Tests
dotnet test tests/MusicSync.PcTray.Tests
dotnet test tests/MusicSync.AndroidApp.Tests
dotnet test tests/MusicSync.Repository.Tests
```

Automated GitHub Actions releases ([`.github/workflows/release.yml`](.github/workflows/release.yml)) trigger on `v*` tags (e.g. `v1.0.0`): building `MusicSync-Server-Setup.exe` (Inno Setup, [`installer/`](installer/README.md)), `PcServer-win-x64.zip` (verifying no leaked `appsettings.Local.json` or keys), signing `MusicSync.apk` from repository secrets, and generating `SHA256SUMS.txt`.

The Android app checks GitHub Releases (in **Settings**, or optionally at most once per day on startup), downloads `MusicSync.apk`, verifies its SHA-256 checksum against `SHA256SUMS.txt`, and launches the Android package installer. Prerelease and suffixed tags (`v1.3.0-rc1`) are skipped. App data is preserved across updates signed with the same key; switching from a local debug build requires a one-time uninstall — details in [`docs/SETUP_XIAOMI.md`](docs/SETUP_XIAOMI.md#11-updating-the-app-from-github-releases).

## Other Documentation

- [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) — system architecture, data flow, REST API contracts & JSON examples, live `.m3u8` + `All` library sync, Media3 player & Android Auto, adding another `IDownloadProvider`.
- [`docs/SETUP_XIAOMI.md`](docs/SETUP_XIAOMI.md) — Xiaomi setup (Autostart, **No restrictions** battery), LAN/Tailscale networking, HTTP security notes, external `.m3u8` players, background playback, and Android Auto setup.
- [`docs/HOME_SERVER.md`](docs/HOME_SERVER.md) — home server in Docker: install, owner password, pairing several phones, updating, backup of `/data`, password reset.
- [`docs/TESTING_DEVICE.md`](docs/TESTING_DEVICE.md) — physical phone & Android Auto test checklist (including the home server with two phones), Windows Firewall, Tailscale, and test result tables.
- [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) and [`LICENSE`](LICENSE) — third-party library notices and license.
- [`SECURITY.md`](SECURITY.md) — private vulnerability reporting and security threat model.
- [`CONTRIBUTING.md`](CONTRIBUTING.md) — development setup, running tests, language conventions, and pull requests.

## License

This project is licensed under the [MIT License](LICENSE).
