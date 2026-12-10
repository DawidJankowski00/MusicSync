# Testing on the Phone and in Android Auto

**English** | [Polski](TESTING_DEVICE.pl.md)

This document describes the one-time network setup (Windows Firewall, optionally Tailscale)
and the test checklist on a physical Xiaomi phone and in a car with Android Auto. The owner
runs the checklist and writes the results into the table at the end.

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

- [ ] The MusicSync app (APK) and a player are installed: VLC / Auxio / Musicolet.
      You can build a test APK in the repository: `dotnet build src/MusicSync.AndroidApp -f net10.0-android -c Debug -p:EmbedAssembliesIntoApk=true`
      (the `*-Signed.apk` file in `src/MusicSync.AndroidApp/bin/Debug/net10.0-android/`).
- [ ] Autostart: Settings → Apps → MusicSync → Autostart (HyperOS/MIUI).
- [ ] Battery: Settings → Apps → MusicSync → Battery saver → **No restrictions**.
- [ ] Android Auto installed and set up (phone + car).
- [ ] The phone and the PC on the same Wi-Fi (LAN test) or both in the tailnet (test away from home).

## 5. Test Checklist (Run by the Owner)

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

### C. Downloading a Playlist

- [ ] Phone: share a playlist from Spotify to MusicSync (Share), or paste the link and choose
      **Download to phone**.
- [ ] Folder: for example `Test AA` (empty = `Music/MusicSync/Playlista`).
- [ ] The phone shows the phases: "PC is downloading", then "Transferring to phone", "Done".
- [ ] PC: the server log shows spotDL progress; `spotDlAvailable` was `true`.
- [ ] Phone: the files are in `Music/MusicSync/Test AA` (file manager or the player library),
      with title and artist.
- [ ] While jobs are active, a progress notification is shown (ForegroundService, MS-16); after
      the screen turns off or you switch to another app, the transfer continues.
- [ ] Ordering the same playlist again: "Saved 0, already there N (of N)" (deduplication).

### D. Offline Player (No Network)

- [ ] Airplane mode (or Wi-Fi and data off).
- [ ] VLC: Library → add the `Music/MusicSync` folder (or `Music`), find the playlist, play it.
- [ ] Auxio / Musicolet: scan the library, choose `Music/MusicSync/Test AA`, play it.
- [ ] Works: title, artist, cover (if any), next/previous track.

### E. Android Auto (in the Car)

- [ ] Connect the phone to the car (USB or wireless); Android Auto starts.
- [ ] In Android Auto, open VLC / Auxio / Musicolet (the player icon in the AA launcher).
- [ ] Choose the playlist from `Music/MusicSync/Test AA` and play it.
- [ ] Works: sound, pause, next/previous, title on the car screen.
- [ ] Works without mobile coverage (if the car/AA needs internet for navigation, describe it in the notes).
- [ ] If the player does not see the folder: add it to the library **before** connecting to the car.

### F. Playlist Updates (`All` Library + `.m3u8`)

Needed: two of **your own** Spotify playlists (editable), for example `Test A` (3–4 tracks) and `Test B`
(2–3 tracks), where **one track is on both** (for example track X). The playlists must be public or
"shared by link" — the PC cannot read a private one (`502`). Record the results in table F
in section 6 (items F1–F11).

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
      com.musicsync.app <id>` — the job id from `adb shell dumpsys jobscheduler | findstr musicsync`;
      if the job is not due yet, WorkManager skips it — then you have to wait.
- [ ] **F11. Turning it off.** Turn the switch off: the message "Automatic update turned off…";
      after a change in Spotify there is no notification for a day. Turn it back on.
- [ ] Clean-up (optional): the app has no button to remove a playlist from the list yet.
      To start from scratch: phone Settings → Apps → MusicSync → Storage → **Clear data**
      (also deletes the PC address and the key), then delete `Test A.m3u8`, `Test B.m3u8` and the test files from `All`
      with a file manager. Without this, the test playlists simply stay on the list.

### G. Built-in Player, Audio Output and Android Auto

Needed: at least two MusicSync playlists on the phone (for example from section F), wired
or USB‑C headphones (if you have them), Bluetooth headphones and a car with Android Auto. Install the new version
**keeping the data** (from the PC, phone in USB debugging mode):
`adb install -r <path>\com.musicsync.app-Signed.apk` (APK built as in section 4; the same key
as the previous version). Record the results in table G in section 6 (items G1–G12).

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

## 6. Test Results

Fill in after the test; do not delete rows — add new ones. In `Notes`, write the number of the item that
did not work and the error text.

| Date | Phone / HyperOS | Network | Car / Android Auto | Player | Result | Notes |
|------|-----------------|---------|--------------------|--------|--------|-------|
| 2026-12-02 | POCO X8 Pro Max, HyperOS 3 (Android 16) | LAN (Wi-Fi 192.168.1.x) | not tested | `musicplayer.playmusic.audioplayer` | OK: A, C, D | A: "Test connection" OK; `/api/health` from the phone (nc through adb) → 200, `spotDlAvailable: true`. The traffic went through the "Allow" rule Windows created for the exe path (the PC's Wi-Fi in the **Public** profile), not through the script's rule (Private profile) — see section 2. C: a 3-track playlist → `Music/MusicSync/tmp1`, correct title/artist/album/duration in MediaStore; the job folder on the PC deleted after the transfer; ordering again without duplicates (still 3 files). D: playback in airplane mode OK, cover visible. |
|      |                 | LAN     |                    | VLC    |        |       |
|      |                 | Tailscale |                  | VLC    |        |       |
|      |                 | LAN     |                    | Auxio  |        |       |

### F Results — Playlist Updates

One row per item and player. `Result`: OK / error / not tested. In `After update`
(F8) write: by itself / after a refresh / after a new import.

| Date | Phone / HyperOS | Player (version) | Item | Result | After update | Android Auto | Notes |
|------|-----------------|------------------|------|--------|--------------|--------------|-------|
| 2026-12-05 | POCO X8 Pro Max, HyperOS 3 (Android 16), LAN | — | migration | OK | — | — | First start of the new version: 3 files from `tmp1` moved to `All` (same sizes), `tmp1.m3u8` with `All/…` paths, message "Moved … 3 tracks, .m3u8 playlists: 1, duplicates removed: 0". The empty `tmp1` folder stays. |
| 2026-12-05 | POCO X8 Pro Max, HyperOS 3 (Android 16), LAN | — | F1 new playlist | OK | — | — | "Moja playlista nr 1" (3 tracks, the same as `tmp1`) shared to MusicSync: replaced the `tmp1` entry (`tmp1.m3u8` deleted), 0 downloads (files in `All` dated 02.12), `.m3u8` in Spotify order, `#EXTM3U` + `All/…`. The screen shows "new +3" although nothing was downloaded (it counts tracks added to the playlist). |
| 2026-12-05 | POCO X8 Pro Max, HyperOS 3 (Android 16), LAN | — | F2 track on two playlists | OK | — | — | "Moja playlista nr 2" (5 tracks, shared "Call Me Baby"): 4 new files, the shared track without a second copy; both `.m3u8` point to `All/pinkinthecup - Call Me Baby - Luxons Remix.mp3`. "Updated 1/1 playlists: new files 4, removed from playlists 0." |
| 2026-12-05 | POCO X8 Pro Max | Poweramp | F3 playback | not tested | — | — | Poweramp is not installed. |
| 2026-12-05 | POCO X8 Pro Max | VLC | F3 playback | not tested | — | — | VLC is not installed. |
| 2026-12-05 | POCO X8 Pro Max | Musicolet 6.14.1 | F3 playback | OK | — | not tested | Playlists → **External playlists** → system file picker in `Music/MusicSync` → `Moja playlista nr 1.m3u8`: "found a set of 3 … tracks from your library", **Play** → queue 1/3 in Spotify order, covers and tags OK. No import. Not checked offline (Wi-Fi on) nor `nr 2` in Musicolet. |
| 2026-12-05 | POCO X8 Pro Max, HyperOS 3 (Android 16), LAN | — | F4 adding in Spotify | OK | — | — | Added "ORZ3U – Leele" to nr 1, **Update playlists**: 1 new file in `All`, appended at the end of `Moja playlista nr 1.m3u8`; `nr 2.m3u8` unchanged (dated 12:59). No crash (build with MS-34). |
| 2026-12-05 | POCO X8 Pro Max | — | F5 removing in Spotify | not tested | — | — | The owner ended the test after F4 (decision 2026-12-05). Covered by the `PlaylistDiff` / `PlaylistUpdateService` unit tests. |
| 2026-12-05 | POCO X8 Pro Max | — | F6 removing a shared track | not tested | — | — | As F5. |
| 2026-12-05 | POCO X8 Pro Max | — | F7 no changes | not tested | — | — | As F5; the "no changes" path checked on the emulator in the MS-34 review (button pressed 10×, no crash). |
| 2026-12-05 | POCO X8 Pro Max | Musicolet 6.14.1 | F8 / F9 after update | not tested | not tested | not tested | As F5; Android Auto needs a car. |
| 2026-12-05 | POCO X8 Pro Max | — | F10 automatic update | not tested | — | — | As F5; the WorkManager job checked on the emulator (MS-29, MS-34). |
| 2026-12-05 | POCO X8 Pro Max | — | F11 turning off | not tested | — | — | As F5; checked on the emulator (MS-29, scenario D). |

### G Results — Built-in Player and Android Auto

One row per item. `Result`: OK / error / not tested (with the reason). Report an error as a separate
task and write its number in `Notes`.

| Date | Phone / HyperOS | App version | Item | Result | Output / car | Notes |
|------|-----------------|-------------|------|--------|--------------|-------|
| 2026-12-07 | POCO X8 Pro Max, HyperOS 4.0 (Android 17) | 6 (main `05d045e`, `adb install -r`) | installation | OK | — | Installation keeping the data: version 1 → 6, `library-index.json` identical before and after (SHA-256 `8353c323…`). |
| 2026-12-07 | POCO X8 Pro Max, HyperOS 4.0 (Android 17) | 6 | G1 start on the Player | OK | speaker | Starts on the **Player** tab: tiles "All tracks", nr 1, nr 2 with covers; "Your playlists": nr 1 — 4 tracks, nr 2 — 5 tracks. No permission banner (music access already granted). logcat: 0 × FATAL. Bug: the tiles cut names to one line without an ellipsis ("Moja playlista" ×2, "Wszystkie") → **MS-53**. |
| 2026-12-07 | POCO X8 Pro Max | 6 | G2–G5 playlist, recently played, search, full screen and queue | not tested | — | The owner ended the test after G1 (decision 2026-12-07). The logic is covered by unit tests (`PlayerHomeViewModel`, `LibrarySearch`, `NowPlayingViewModel`, `QueueViewModel`); the screens were checked on the emulator in the MS-43 and MS-44 reviews. |
| 2026-12-07 | POCO X8 Pro Max | 6 | G6–G7 screen off, interruptions | not tested | — | As G2. On the emulator, playback with the media notification was checked in MS-42. |
| 2026-12-07 | POCO X8 Pro Max | 6 | G8–G10 headphones, Bluetooth, choosing the output | not tested | — | As G2. On the emulator (MS-46) only the speaker: icon, name and the system output picker from the bar and the full screen; switching to headphones not checked on a device. |
| 2026-12-07 | POCO X8 Pro Max | 6 | G11–G12 Android Auto | not tested | not tested | As G2; needs a car and "Unknown sources" turned on. The browse tree was checked only by the `BrowseTree` unit tests (MS-45; the Desktop Head Unit was not used). |

## 7. Troubleshooting

| Symptom | Check |
|---------|-------|
| "No connection to the PC server" on the LAN | `Server:Port` set; IP from `ipconfig`; firewall (section 2); Wi-Fi in the Private profile; the phone on the same network. |
| LAN works, Tailscale does not | Tailscale active on both devices, the same account; the Tailscale adapter profile (section 2); `tailscale ip -4` matches the address in Settings. |
| 401 / "invalid key" | The key from `Server:ApiKey` in `appsettings.Local.json` (no spaces); saved in Settings. |
| `spotDlAvailable: false` | `spotdl`, `yt-dlp` or FFmpeg missing on the PC; "Update tools on the PC" in Settings or the server README. |
| The phone stops the transfer in the background | Autostart and the "No restrictions" battery setting (section 4); notification permission (without it Android 13+ hides the service notification). An interrupted download resumes where it stopped (MS-15). |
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

- A foreground service keeps the background transfer alive (MS-16), but HyperOS may still kill it without
  Autostart and the "No restrictions" battery setting (section 4).
- A file is retried up to 5 times (resume with `Range`, MS-15); a file that still does not
  download stays on the PC, and the server cleans it up itself after 24 h (`JobCleanup`).
- HTTP without TLS: the key is unencrypted on the LAN; Tailscale encrypts. Do not forward port `5222` on the router.
- An external player in Android Auto shows what it reports as its own library — the folder
  must be added in the player. The built-in MusicSync player sees the library right away, but in the car
  it appears only after "Unknown sources" is turned on in Android Auto (an app from outside the Play Store).
