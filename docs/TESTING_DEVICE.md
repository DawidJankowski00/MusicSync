# Testing on the Phone and in Android Auto

**English** | [Polski](TESTING_DEVICE.pl.md)

This document describes the one-time network setup (Windows Firewall, optionally Tailscale)
and the test checklist on a physical Xiaomi phone and in a car with Android Auto. Run
the checklist and write the results into the tables at the end.

Goal: the phone on home Wi-Fi (or through Tailscale away from home) connects to the MusicSync
server on the PC, downloads a playlist to `Music/MusicSync`, and the files play offline in VLC /
Auxio / Musicolet — also on the Android Auto screen. Section F checks playlist updates: a change
to a playlist in Spotify is visible after **Update playlists** in the `.m3u8` file, in the player
and in Android Auto.

## 1. Requirements

- Windows 10/11 with the `MusicSync.PcServer` server running and `Server:Port` set
  in `src/MusicSync.PcServer/appsettings.Local.json` (example in the [README](../README.md): `5222`).
  Without `Server:Port` the server listens only on `localhost` and the phone cannot connect.
- A phone with Android 10+ (the MusicSync app installed from the APK).
- The phone and the PC on the same Wi-Fi network. For the test away from home: Tailscale on both devices.
- A player with Android Auto support: VLC, Auxio or Musicolet (one is enough, two are better).

The port throughout this document is `5222`; if your `appsettings.Local.json` has another one, use yours.

## 2. Windows Firewall — Rule for the API Port

The phone connects to the API port, so Windows must let it through on a private network. The
[`scripts/firewall.ps1`](../scripts/firewall.ps1) script adds a TCP rule for the Private profile
only (home network); on a public network the port stays closed.

```powershell
# Preview without changing the system (no administrator needed):
powershell -ExecutionPolicy Bypass -File scripts/firewall.ps1 -Port 5222 -WhatIf

# Add the rule — PowerShell as administrator (Win+X → Terminal (Admin)):
powershell -ExecutionPolicy Bypass -File scripts/firewall.ps1 -Port 5222

# Remove the rule:
powershell -ExecutionPolicy Bypass -File scripts/firewall.ps1 -Remove
```

- `-Port` must equal `Server:Port` from `appsettings.Local.json`.
- The script is idempotent: before adding, it removes an old rule with the same name.
- The script (also with `-WhatIf`) prints the profile of every active network and warns when one
  is **Public** — Windows often marks home Wi-Fi this way, and then the rule does not work.
- At the first server start Windows may ask about network access for
  `MusicSync.PcServer.exe`. "Allow" creates a separate rule for **that one exe path** (usually
  in the Public profile, for all ports) — every new build folder gets another one. It is better to
  choose "Cancel" and use the script's rule on the Private network. Old rules of this kind are listed by
  `Get-NetFirewallRule -DisplayName "*MusicSync.PcServer*"`.
- Check: `Get-NetFirewallRule -DisplayName "MusicSync PC API (TCP)"`.
- The rule works only on a **Private** network. Check the profile of your home Wi-Fi:

  ```powershell
  Get-NetConnectionProfile
  ```

  If `NetworkCategory` is `Public`, make the network private (take the interface name from the output):

  ```powershell
  Set-NetConnectionProfile -InterfaceAlias "Wi-Fi" -NetworkCategory Private
  ```

- **Tailscale:** Windows may see the Tailscale adapter as a Public network, and then the
  Private profile rule does not cover it. If the phone cannot connect over the tailnet, check
  `Get-NetConnectionProfile`; make the Tailscale adapter Private (as above) or add a separate
  rule for that interface only:

  ```powershell
  New-NetFirewallRule -DisplayName "MusicSync PC API (Tailscale)" -Direction Inbound -Action Allow `
    -Protocol TCP -LocalPort 5222 -Profile Public -InterfaceAlias "Tailscale"
  ```

  The script deliberately does not open the Public profile for the whole computer.

## 3. Tailscale (Optional — Access Outside Home Wi-Fi)

Why: the phone on LTE reaches the server without port forwarding on the router, and the traffic is
encrypted. Do not expose port `5222` directly to the internet.

**PC:**

1. Install Tailscale for Windows (https://tailscale.com/download) and sign in.
2. Read the PC address: `tailscale ip -4` (for example `100.101.102.103`) or the MagicDNS name from the admin panel.
3. Make sure the server has `Server:Port` set (listening on all interfaces).
4. Let the port through the firewall (section 2, with the note about the Tailscale adapter profile).

**Xiaomi phone:**

1. Install Tailscale from Google Play and sign in with **the same account** as on the PC.
2. Turn on the Tailscale VPN; accept the system prompt about the VPN connection.
3. In HyperOS, add Tailscale to Autostart and set the battery to "No restrictions" (otherwise the tunnel
   drops in the background).
4. In MusicSync → Settings, enter `http://100.x.y.z:5222` and the `X-Api-Key` key, save and choose
   "Test connection".

**Security:** the MVP works over HTTP (no TLS). On home Wi-Fi the `X-Api-Key` key travels
unencrypted — trust only your own network. Tailscale encrypts the traffic between the phone and the PC.

## 4. Xiaomi Phone / HyperOS — Before the Test

- [ ] The MusicSync app (`MusicSync.apk`) and a player are installed: VLC / Auxio / Musicolet.
      For phones that should receive in-app updates, install the signed release `MusicSync.apk` from GitHub Releases
      (do not use a local `Debug` build: it uses a different signing key, so Android refuses in-app updates; switching from a local `Debug` build requires uninstalling first, while music in `Music/MusicSync` stays).
      If you test a local build on a phone without in-app updates: `dotnet build src/MusicSync.AndroidApp -f net10.0-android -c Release -p:AndroidPackageFormat=apk`.
- [ ] Autostart: Settings → Apps → MusicSync → Autostart (HyperOS/MIUI).
- [ ] Battery: Settings → Apps → MusicSync → Battery saver → **No restrictions**.
- [ ] Android Auto installed and set up (phone + car).
- [ ] The phone and the PC on the same Wi-Fi (LAN test) or both in the tailnet (test away from home).

## 5. Test Checklist

Record each item as OK or an error with a short description. The numbering is used in the results table.

### A. Connection on the LAN

- [ ] PC: the server is running (`dotnet run --project src/MusicSync.PcServer`).
- [ ] PC: `http://localhost:5222/api/health` returns 200 and `spotDlAvailable: true`.
- [ ] PC: the firewall rule from section 2 exists, and the home Wi-Fi is in the Private profile.
- [ ] Phone: turn off Tailscale (a pure LAN test).
- [ ] Phone → Settings: address `http://<PC-LAN-IP>:5222`, key, **Save**, **Test connection** → OK.

### B. Connection through Tailscale (Away from Home)

- [ ] Phone: Wi-Fi off, mobile data on, Tailscale active.
- [ ] Settings: address `http://100.x.y.z:5222`, **Save**, **Test connection** → OK.
- [ ] Back on Wi-Fi: the LAN address still works (or switch back to it in Settings).

### C. Downloading an Album

Playlists take another path and ignore the folder name; they are tested in section F.

- [ ] Phone: share an album from Spotify to MusicSync (Share), or paste the link and choose
      **Download to phone**.
- [ ] Folder: `Test AA`.
- [ ] The phone shows the phases: "PC is downloading", then "Transferring to phone", "Done".
- [ ] PC: the server log shows spotDL progress; `spotDlAvailable` was `true`.
- [ ] Phone: right after "Done", without restarting the app, `Test AA` is on the **Add playlist** and
      **Player** tabs with all its tracks, with title and artist. In a file manager the files are in
      `Music/MusicSync/All`, and there is `Music/MusicSync/Test AA.m3u8`.
- [ ] While jobs are active, a progress notification is shown (ForegroundService); after
      the screen turns off or you switch to another app, the transfer continues.
- [ ] Two other albums with the **folder field empty**: each has its own entry named after the album.
- [ ] One of those two albums again, folder empty: still one entry with the same number of tracks, and no
      second copies (`… (2).mp3`) in `All`.

### D. Offline Player (No Network)

- [ ] Airplane mode (or Wi-Fi and data off).
- [ ] VLC: Library → add the `Music/MusicSync` folder (or `Music`), find the playlist, play it.
- [ ] Auxio / Musicolet: scan the library, open `Music/MusicSync/Test AA.m3u8`, play it.
- [ ] Works: title, artist, cover (if any), next/previous track.

### E. Android Auto (in the Car)

- [ ] Connect the phone to the car (USB or wireless); Android Auto starts.
- [ ] In Android Auto, open VLC / Auxio / Musicolet (the player icon in the AA launcher).
- [ ] Choose the `Test AA` playlist and play it.
- [ ] Works: sound, pause, next/previous, title on the car screen.
- [ ] Works without mobile coverage (if the car/AA needs internet for navigation, describe it in the notes).
- [ ] If the player does not see the playlist: add the `Music/MusicSync` folder to the library **before** connecting to the car.

### F. Playlist Updates (`All` Library + `.m3u8`)

Needed: two of **your own** Spotify playlists (editable), for example `Test A` (3–4 tracks) and `Test B`
(2–3 tracks), where **one track is on both** (for example track X). The playlists must be public or
"shared by link" — the PC cannot read a private one (`502`). Record the results in table F
in section 6 (items F1–F12).

- [ ] **F1. New playlist.** Share `Test A` to MusicSync. On the phone: files in
      `Music/MusicSync/All`, the file `Music/MusicSync/Test A.m3u8`; on the **Add playlist** tab, `Test A`
      with the number of tracks. In a file manager the `.m3u8` starts with `#EXTM3U`, and the paths are `All/…`.
- [ ] **F2. A track on two playlists.** Share `Test B`. Only the tracks that were missing were added to `All`
      (track X has **no** `… (1).mp3` copy); `Test B.m3u8` points to the same file X
      as `Test A.m3u8`.
- [ ] **F3. Player.** In the player (section 4.3 of [SETUP_XIAOMI](SETUP_XIAOMI.md): Poweramp /
      VLC — folder added; Musicolet — Playlists → External playlists → the `.m3u8` file) both playlists have the right tracks in Spotify
      order and play offline.
- [ ] **F4. Adding a track in Spotify.** Add a new track Y (not in `All`) to `Test A`.
      Phone: **Update playlists**. The message "Updated 2/2 playlists: new files 1,
      removed from playlists 0."; Y is in `All` and in `Test A.m3u8`; `Test B.m3u8` unchanged.
- [ ] **F5. Removing a track in Spotify.** Remove from `Test A` a track Z that is not on `Test B`.
      **Update playlists**. Z disappears from `Test A.m3u8`, but the file Z **stays** in `All`; the main
      screen shows "Tracks outside playlists: 1 (they stay in Music/MusicSync/All)."
- [ ] **F6. Removing a shared track.** Remove X from `Test B` (it stays on `Test A`).
      **Update playlists**. X disappears from `Test B.m3u8`, is still in `Test A.m3u8`, the file X
      is in `All` (the "outside playlists" counter does **not** go up).
- [ ] **F7. No changes.** **Update playlists** once more without changes in Spotify: nothing is
      downloaded, "new files 0", the `.m3u8` files have the same modification date as a moment ago.
- [ ] **F8. Player after the update.** Refresh the library (Poweramp / VLC) or open the file again
      in Musicolet (External playlists). Write in the notes whether the new contents appeared
      **by themselves**, after a refresh, or only after opening the file again.
- [ ] **F9. Android Auto after the update.** Connect the car, open the player, choose `Test A`:
      Y is there, Z is not, it plays offline; `Test B` without X.
- [ ] **F10. Automatic update.** Settings → **Playlists**: the switch "Update playlists
      automatically once a day" is on. Change something in `Test A` in Spotify (add a
      track), leave the PC on and the phone on Wi-Fi, do not open MusicSync. Within a day the
      notification "MusicSync — playlists updated" with `Test A: +1, −0` arrives, and Settings shows
      the date of the last automatic update. No changes in Spotify — no notification.
      Faster (from the PC, phone in USB debugging mode): `adb shell cmd jobscheduler run -f
      -n androidx.work.systemjobscheduler com.musicsync.app <id>` — the job id from `adb shell dumpsys jobscheduler | findstr musicsync`;
      if the job is not due yet, WorkManager skips it — then you have to wait.
- [ ] **F11. Turning it off.** Turn the switch off: the message "Automatic update turned off…";
      after a change in Spotify there is no notification for a day. Turn it back on.
- [ ] **F12. Deleting a playlist.** On the **Add playlist** tab tap **Delete** on `Test B` and choose
      "Delete playlist, keep tracks in All": `Test B` disappears from the list and from the Player tab,
      `Test B.m3u8` is gone, its tracks stay in `All`, `Test A` still plays, and **Update playlists** no longer
      updates `Test B`. Share `Test B` again, then delete it from its view on the **Player** tab (**Delete** at the
      top) with "Also delete tracks that are in no other playlist (N)": the message says how many tracks were
      deleted; track X (also on `Test A`) stays in `All` and `Test A` still plays it. A track that is playing
      right now is kept, and the message says so.
- [ ] Clean-up (optional): delete the test playlists with **Delete** (F12), choosing to delete their tracks too.

### G. Built-in Player, Audio Output and Android Auto

Needed: at least two MusicSync playlists on the phone (for example from section F), wired
or USB‑C headphones (if you have them), Bluetooth headphones and a car with Android Auto. Install the release
`MusicSync.apk` from GitHub Releases (or update from Settings → **App update**, keeping the data;
only when switching from an older local Debug build uninstall it first). Record the results in table G in section 6 (items G1–G12).

- [ ] **G1. Start on the Player.** Start MusicSync: the **Player** tab opens (not
      "Add playlist"), playlist tiles and "All tracks" with covers are visible. If a
      banner asking for access to music appears — tap it and allow; tracks from the previous installation appear.
- [ ] **G2. Playlist.** Open a playlist: tracks in Spotify order, the number of tracks matches
      the `.m3u8`. Tap the third track — it plays, and the current track bar shows the title, artist and cover.
      **Shuffle** plays in another order.
- [ ] **G3. Recently played.** Play something from the second playlist; on the Player screen, in
      "Recently played", both playlists are at the start (newest first). After closing the app
      (remove it from recent apps) and opening it again, the list is the same, and the bar shows the last track
      at the point where it stopped.
- [ ] **G4. Search.** Magnifier → type part of a title without Polish diacritics (for example `zolw` for
      "Żółw") and part of an artist name: results appear, a tap plays the track.
- [ ] **G5. Full screen and queue.** Tap the current track bar: full screen (source "Playing
      from playlist …", seeking with the slider, previous / next, shuffle, repeat). **Queue**:
      the current track and the next ones; the list does not jump while playing; tapping a track jumps to it.
- [ ] **G6. Screen off.** Play, lock the phone for at least 10 minutes (without a charger).
      The music plays the whole time; the lock screen has controls (pause, next) with the cover; the
      notification too. If the music stops — note after how many minutes and check the battery settings
      ([SETUP_XIAOMI](SETUP_XIAOMI.md), section 2).
- [ ] **G7. Interruptions.** While playing, call the phone (or start navigation with a voice
      prompt): the music pauses / ducks and comes back after the call.
- [ ] **G8. Headphones.** Plug in wired / USB‑C headphones (if you have them): sound in the headphones; the output
      icon on the bar turns orange, the full screen shows the headphones' name. Unplug the headphones:
      the music **pauses** (it does not suddenly play from the speaker), the icon goes back to "Speaker". The play/pause button
      on the headphones (if any) works.
- [ ] **G9. Bluetooth.** Connect BT headphones while playing: sound in the headphones, orange icon,
      the headphones' name on the full screen. Disconnect BT: the music pauses, the icon goes back to "Speaker".
- [ ] **G10. Choosing the output.** With BT headphones connected, tap the output icon on the bar: the
      system output picker opens (not the full screen). Choose **this phone** — sound from the speaker,
      grey "Speaker" icon; choose the headphones — the sound goes back to them. The same from the full screen.
- [ ] **G11. Android Auto — visibility.** After turning on "Unknown sources" ([SETUP_XIAOMI](SETUP_XIAOMI.md),
      section 4.4), connect the car: **MusicSync** is in the Android Auto launcher with the app icon.
- [ ] **G12. Android Auto — playback.** In the car: "Recently played", "Playlists" → a playlist
      → the track plays from the chosen one; previous / next and pause from the steering wheel or the car screen; title,
      artist and cover on the car screen; search (by voice, or by keyboard when parked) finds the track.
      Works without coverage (airplane mode also turns off the car's Bluetooth/Wi-Fi — then it is enough that
      the tracks play without mobile data). After disconnecting the car, the phone does not keep playing from the speaker.

### H. App Updates (from GitHub Releases)

Needed: the phone and the PC on the previous release, and a newer release published on GitHub
(a `vX.Y.Z` tag starts the release workflow, which publishes the setup, the APK and `SHA256SUMS.txt`).
The PC app checks for updates from version 1.3.0 on; to test the PC update, install the 1.3.0 setup
first and wait for the next release. The phone app checks from version 1.2.0 on. Record the results in
table H in section 6 (items H1–H5).

- [ ] **H1. Phone update.** Phone on the older version: Settings → **App update** → **Check for updates**:
      "Download and install X.Y.Z" appears. Tap it: the download progress shows, then the Android install
      prompt (allow installing from MusicSync once if asked). After installing: Settings shows
      "Installed version: X.Y.Z"; the PC address, the key, the playlists and the library are unchanged.
- [ ] **H2. PC update — offer.** PC app on the older version (right after start, or tray → **Configuration…**
      → **Updates** → **Check for updates**): a balloon "MusicSync Server X.Y.Z is available", the tray menu item
      **Update to X.Y.Z** and the button **Install update X.Y.Z** in the configuration window.
- [ ] **H3. PC update — install.** Click **Update to X.Y.Z** (or the balloon): Windows asks for administrator
      rights (UAC) — confirm. The tray icon disappears, the installer runs without windows, and after a short
      while the app starts again with the balloon "Now running version X.Y.Z". The configuration window
      shows the same port and key; the phone still connects (Settings → **Test connection**). The autostart
      choice in the tray menu is unchanged.
- [ ] **H4. Declined UAC.** Repeat H3 with an offer still open (or on another PC) and choose **No** in the UAC
      prompt: nothing is installed, the app keeps running and shows "The update was cancelled in the administrator prompt.".
- [ ] **H5. No network.** Turn off Wi-Fi / unplug the network cable and check for updates on both devices:
      the phone shows "Could not check for updates: no connection to GitHub.", the PC shows
      "Could not reach GitHub: …", both in the system language. No crash; after turning the network back on,
      the check works again.

### I. Fresh Install on the PC and Phone Connection Without a Console

This test follows the "Install in 5 minutes" path of the README as a non-technical user would: no
console and no scripts. Record the results in table I in section 6 (items I1–I7).

- [ ] **I1. Download.** From GitHub Releases, download `MusicSync-Server-Setup.exe` on the PC and
      `MusicSync.apk` on the phone.
- [ ] **I2. PC install and SmartScreen.** Run the setup. If SmartScreen appears ("Windows protected
      your PC"), **More info** → check the file name → **Run anyway** is enough; confirm UAC; autostart is
      ticked by default and the install ends without an error.
- [ ] **I3. Configuration window and tools without a console.** After the install the configuration
      window opens (no black console window), the tray has the **MusicSync Server** icon, an access key
      is generated, the phone address list shows a LAN address, and spotDL, yt-dlp and FFmpeg download
      by themselves to `%LOCALAPPDATA%\MusicSync\tools` (status "ready" in the end).
- [ ] **I4. PC restart.** Restart the PC. After signing in to Windows the server starts by itself in the
      tray (no console window) and answers the phone.
- [ ] **I5. APK and Find computer.** Install the APK on a phone in the same Wi-Fi, Settings → **Find computer on
      the network**, tap the PC found: the address fills in by itself.
- [ ] **I6. Key and Test connection.** Scan the QR code from the configuration window (or type the key),
      **Save** → **Test connection**: the server connection works and spotDL is available.
- [ ] **I7. Playlist without a console.** In Spotify, share a short playlist → **MusicSync**. The tracks
      download to `Music/MusicSync/All` with a `.m3u8`, and the built-in player plays them.

### J. Home Server in Docker and Two Phones

This test follows [HOME_SERVER.md](HOME_SERVER.md) on an always-on computer with Docker and two phones
(J1–J8). Record the results in table J in section 6.

- [ ] **J1. Start.** `docker compose -f deploy/docker/docker-compose.yml up -d --build` ends without an
      error and `docker compose -f deploy/docker/docker-compose.yml ps` shows `healthy`.
- [ ] **J2. Owner password.** The setup code from the log opens **Set the owner password** at
      `http://<computer address>:5222/admin`; after **Set password** the page shows **Paired phones**,
      **Server status** and **Settings**. **Server status** lists spotDL, yt-dlp and FFmpeg.
- [ ] **J3. Two phones.** Add phone 1 and phone 2 in **Paired phones**; each scans its own QR code
      (**Settings** → **Scan QR code**) and **Test connection** passes on both.
- [ ] **J4. Download on both.** Each phone shares a short playlist → **MusicSync**; the tracks arrive on
      both phones and play in the built-in player.
- [ ] **J5. Remove one.** **Remove** phone 2: its **Test connection** fails at once, phone 1 still works.
      Add phone 2 again with a new QR code: it works again.
- [ ] **J6. Restart and update.** `docker compose -f deploy/docker/docker-compose.yml up -d --build`
      again (or a restart of the computer): both phones work without pairing, the password still signs in.
- [ ] **J7. Backup and restore.** Make the backup from section 7 of the guide, remove the volume
      (`docker compose -f deploy/docker/docker-compose.yml down -v`), start again and restore: both phones
      and the password work.
- [ ] **J8. Forgotten password.** The reset from section 9 of the guide prints a new setup code; a new
      password can be set and both phones keep working.

## 6. Test Results

Fill in after the test; keep the header and add your own rows below the example row. In `Notes`, write the number of the item that did not work and the error text.

| Date | Phone / OS | Network | Car / Android Auto | Player | Result | Notes |
|------|------------|---------|--------------------|--------|--------|-------|
| *(example)* 2026-01-15 | Example Phone, Android 14 | LAN (`192.0.2.x`) | wired | VLC | OK | All items A–E passed offline and online |
|      |            | LAN     |                    | VLC    |        |       |
|      |            | Tailscale |                  | VLC    |        |       |
|      |            | LAN     |                    | Auxio  |        |       |

### F Results — Playlist Updates

One row per item and player. `Result`: OK / error / not tested. In `After update` (F8) write: by itself / after a refresh.

| Date | Phone / OS | Player (version) | Item | Result | After update | Android Auto | Notes |
|------|------------|------------------|------|--------|--------------|--------------|-------|
| *(example)* 2026-01-15 | Example Phone, Android 14 | VLC 3.5 | F1 new playlist | OK | — | — | Sample Playlist (3 tracks) saved to `All/` and `Sample Playlist.m3u8` |
| 2026-12-14 | Phone, HyperOS | built-in player 1.3.1 | F10 automatic update | OK | by itself | — | Owner reports the automatic update works |
| 2026-12-14 | Phone, HyperOS | built-in player 1.3.1 | F11 turning it off | OK | — | — | Owner reports it works |
|      |            |                  |      |        |              |              |       |

### G Results — Built-in Player and Android Auto

One row per item. `Result`: OK / error / not tested (with the reason). Report an error as a GitHub issue and link it in `Notes`.

| Date | Phone / OS | App version | Item | Result | Output / car | Notes |
|------|------------|-------------|------|--------|--------------|-------|
| *(example)* 2026-01-15 | Example Phone, Android 14 | 1.0.0 | G1 start on the Player | OK | speaker | Displays Sample Playlist with cover art |
|      |            |             |      |        |              |       |

### H Results — App Updates

One row per item and device. `Result`: OK / error / not tested (with the reason).

| Date | Device / OS | From version | To version | Item | Result | Notes |
|------|-------------|--------------|------------|------|--------|-------|
| *(example)* 2026-01-15 | Example Phone, Android 14 | 1.2.0 | 1.3.0 | H1 phone update | OK | Settings and playlists unchanged |
| 2026-12-14 | Phone, HyperOS | 1.1.0 | 1.3.1 | H1 phone update | error | Downloaded and verified, then Android "App not installed". Probable cause: the installed app was signed with a different key (local build). |
| 2026-12-14 | Phone, HyperOS | 1.3.x (GitHub APK) | 1.3.1 | H1 phone update | OK | After reinstalling from the GitHub APK, the in-app update installs |
| 2026-12-14 | PC, Windows 11 | 1.3.0 | 1.3.1 | H2 PC offer | OK | |
| 2026-12-14 | PC, Windows 11 | 1.3.0 | 1.3.1 | H3 PC install | OK | Updated and running 1.3.1 |
| 2026-12-14 | PC, Windows 11 | — | — | H4 declined UAC | not tested | PC already on the newest version; covered by automated tests and a manual check with a local release server |
| 2026-12-14 | Phone + PC | 1.3.1 | — | H5 no network | OK | Readable message in Polish on both, works again with the network |

### Language Results — English and Polish

Phone with the system language switched, the tray app and the installer (`/LANG=english` for English). `Result`: OK / error / not tested.

| Date | Device / OS | App version | Language | Result | Notes |
|------|-------------|-------------|----------|--------|-------|
| 2026-12-14 | Phone, HyperOS | 1.3.1 | English and Polish | OK | Tabs, notifications and Android Auto; no untranslated or cut-off text reported |
| 2026-12-14 | PC, Windows 11 | 1.3.1 | English and Polish | OK | Tray app and installer; no untranslated or cut-off text reported |

### I Results — Fresh Install and Phone Connection

One row per item. `Result`: OK / error / not tested (with the reason).

| Date | PC / phone | Release | Item | Result | Notes |
|------|------------|---------|------|--------|-------|
| 2026-12-14 | PC, Windows 11 / phone, HyperOS | 1.3.0–1.3.1 | I1–I3 download, install, configuration and tools | OK | Fresh configuration: the server waited for a key, then the key was saved in the window and the tools downloaded by themselves |
| 2026-12-14 | PC, Windows 11 | 1.3.1 | I4 restart and autostart | not tested | Not reported by the owner |
| 2026-12-14 | phone, HyperOS | 1.3.1 | I5–I7 APK, connection, playlist | OK | The phone connected and a 49-track playlist downloaded |

### J Results — Home Server and Two Phones

One row per item. `Result`: OK / error / not tested (with the reason).

| Date | Computer / phones | Release | Item | Result | Notes |
|------|-------------------|---------|------|--------|-------|
|      |                   |         | J1–J2 start and owner password | | |
|      |                   |         | J3–J5 two phones, download, remove | | |
|      |                   |         | J6–J8 update, backup, password reset | | |

## 7. Troubleshooting

| Symptom | Check |
|---------|-------|
| "No connection to the PC server" on the LAN | `Server:Port` set; IP from `ipconfig`; firewall (section 2); Wi-Fi in the Private profile; the phone on the same network. |
| LAN works, Tailscale does not | Tailscale active on both devices, the same account; the Tailscale adapter profile (section 2); `tailscale ip -4` matches the address in Settings. |
| 401 / "invalid key" | The key from `Server:ApiKey` in `appsettings.Local.json` (no spaces); saved in Settings. |
| `spotDlAvailable: false` | `spotdl`, `yt-dlp` or FFmpeg missing on the PC; "Update tools on the PC" in Settings or the server README. |
| The phone stops the transfer in the background | Autostart and the "No restrictions" battery setting (section 4); notification permission (without it Android 13+ hides the service notification). An interrupted download resumes where it stopped. |
| The phone cannot connect although the rule exists | `Get-NetConnectionProfile`: Wi-Fi in the `Public` profile — set it to `Private` (section 2). |
| Android Auto does not show MusicSync | "Unknown sources" in the Android Auto developer settings and MusicSync checked in "Customise launcher" ([SETUP_XIAOMI](SETUP_XIAOMI.md), section 4.4); then force stop Android Auto and connect the car again. |
| The built-in player stops with the screen off | Autostart and the "No restrictions" battery setting, notifications on ([SETUP_XIAOMI](SETUP_XIAOMI.md), section 2). |
| The player does not show tracks from the previous installation | Music access permission (the banner on the **Player** tab, or the "Music and audio" permission). |
| Android Auto does not show an external player | The player must support AA (VLC/Auxio/Musicolet); install it and start it once on the phone; choose the player icon in AA. |
| The player does not see the files | Add the `Music/MusicSync` folder to the player's library and rescan. |
| "Update playlists" ends with an error for one playlist | A private playlist or one generated for an account (Daily Mix) — the PC cannot read it (`502`); make it public. The other playlists are updated anyway. |
| The playlist in the player has the old contents | Refresh the player's library; in Musicolet, open the file again through Playlists → External playlists (a copy from "Add to Musicolet playlist" does not follow changes) ([SETUP_XIAOMI](SETUP_XIAOMI.md), section 4.3). |
| `All` has a track that is on no playlist | Intended: tracks removed in Spotify stay on the phone; the "Tracks outside playlists" counter on the **Add playlist** tab. |

## 8. Known Limitations (MVP)

- A foreground service keeps the background transfer alive, but HyperOS may still kill it without
  Autostart and the "No restrictions" battery setting (section 4).
- A file is retried up to 5 times (resume with `Range`); a file that still does not
  download stays on the PC, and the server cleans it up itself after 24 h (`JobCleanup`).
- HTTP without TLS: the key is unencrypted on the LAN; Tailscale encrypts. Do not forward port `5222` on the router.
- An external player in Android Auto shows what it reports as its own library — the folder
  must be added in the player. The built-in MusicSync player sees the library right away, but in the car
  it appears only after "Unknown sources" is turned on in Android Auto (an app from outside the Play Store).
