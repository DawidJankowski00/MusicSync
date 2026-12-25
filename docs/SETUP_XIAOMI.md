# Setting Up a Xiaomi Phone (HyperOS / MIUI), the Network and Android Auto

**English** | [Polski](SETUP_XIAOMI.pl.md)

This guide describes how to set up the `MusicSync` app on Xiaomi phones (HyperOS / MIUI) and on a local network or through Tailscale, so that transfers run reliably and downloaded tracks show up in Android Auto.

## 1. Installation and Permissions on the Phone

1. Install the `MusicSync.apk` file from a GitHub Releases release (or deploy it locally from Visual Studio / `dotnet build`).
2. **No broad storage permissions:** MusicSync saves tracks through Android `MediaStore` straight into the public `Music/MusicSync/{folder}` folder, so it **does not need** and does not ask for `MANAGE_EXTERNAL_STORAGE` or `WRITE_EXTERNAL_STORAGE`.
3. On Android 13+, accept the **Notifications** request (`POST_NOTIFICATIONS`) at the first start to see notifications about background work.

### 1.1. Updating the App from GitHub Releases

A new version is installed from the app itself: the **Settings** tab (at the bottom of the screen) → the **App update** section.

1. The section shows the installed version. **Check for updates** asks GitHub for the latest release (`releases/latest`, no sign-in). Test releases (a tag with a suffix, for example `v1.3.0-rc1`, or marked as pre-release) are skipped.
2. When there is a newer version, a **Download and install X.Y.Z** button appears. The app downloads `MusicSync.apk` and `SHA256SUMS.txt`, checks the size and the SHA-256 checksum, and only then opens the system installer. A file with a wrong checksum is deleted right away and nothing is installed.
3. The first time, Android asks for the **Install unknown apps** permission for MusicSync (on Xiaomi: **Settings → Apps → Special permissions → Install unknown apps → MusicSync**). Turn it on, go back to MusicSync and press the button again — the downloaded and checked file is not downloaded again. HyperOS may scan the file before installing; that is a normal system window.
4. You always confirm the installation in the system window — the app cannot install anything silently (it has only the `REQUEST_INSTALL_PACKAGES` permission).
5. The **Check at startup (at most once a day)** switch (on by default) checks GitHub in the background when the app opens, at most once a day, and shows a notification about a new version — only once per version. A start without a network does not count as a check.
6. The message "GitHub is limiting requests for now" means the limit of the anonymous GitHub API (60 requests per hour from one IP address); try again later.

**What stays after an update.** An update to a version signed with **the same key** keeps all app data: the PC server address, the `X-Api-Key` key, the settings, the library index and the downloaded tracks in `Music/MusicSync`.

**Exception — moving from a locally built version.** A version deployed from Visual Studio / `dotnet build` is signed with the debug key, and a GitHub Releases release with the release key. Android will not install one over the other ("App not installed" / package conflict). In that case, uninstall MusicSync once, install `MusicSync.apk` from Releases and enter the server address and the `X-Api-Key` key again in **Settings**. The music files in `Music/MusicSync` stay on the phone. Later updates from Releases work without uninstalling.

## 2. Xiaomi Settings (HyperOS / MIUI) — Background Work

HyperOS and MIUI stop background processes aggressively and throttle transfers when the screen is locked. Before a longer download, set the following for the **MusicSync** app:

1. **Autostart in the background:**
   - Open **Settings → Apps → Manage apps → MusicSync**.
   - Turn on **Autostart**.
2. **Battery saver — "No restrictions":**
   - On the same screen, open **Battery saver** (or **Battery**).
   - Choose **No restrictions** (instead of the default *Battery saver (recommended)*).
3. **Lock in the recent apps view (optional, recommended on HyperOS):**
   - Open the recent apps view, hold the **MusicSync** card and tap the **lock** icon, so the system does not close the app when it frees memory.

The same settings apply to **background playback** with the built-in player (the **Player** tab). The playback service stays in the foreground with a media notification, but HyperOS without Autostart and the **No restrictions** battery setting can stop it after a few minutes with the screen off — the music stops and the notification disappears. If this happens, also check:

4. **Notifications:** **Settings → Apps → MusicSync → Notifications** turned on (without them Android 13+ hides the lock screen controls).
5. **Access to music:** at the first start of a new installation the player asks for access to audio files. Without it, it sees only the tracks downloaded by this installation; tracks from a previous one (`Music/MusicSync/All`) appear after you tap the button on the banner that asks for music access, or after you turn on **Music and audio** in **Settings → Apps → MusicSync → Permissions**.

## 3. Network Connection, Tailscale and API Key Security

### 3.1. Find Computer on the Network (Recommended)

When the computer has MusicSync Server installed (`MusicSync-Server-Setup.exe`, [README](../README.md#5-minute-install)) and the phone is on the same Wi-Fi network:

1. On the computer, open the configuration window (the **MusicSync Server** tray icon → **Configuration…**). You will see the **Access key** and the addresses in the **Address for your phone** part.
2. On the phone: the **Settings** tab → **Find computer on the network**. For about 3 seconds the phone looks for computers running MusicSync and shows a list "NAME — http://address:port".
3. Tap your computer. The address is filled in the **Server address** field and the cursor moves to the key field.
4. Copy the key from the window on the computer (the field hints "Key from the MusicSync window on the computer") and tap **Save**, then **Test connection**.

**Faster with a QR code:** tap **Scan QR code** and point the camera at the code in the configuration window. The phone checks the address and the key and, when the server accepts them, saves them itself. When it does not, the saved settings stay as they were and the message says what to do.

![Phone settings: Find computer on the network](images/phone-settings-find-computer-en.png)

The search does not send the key. The computer answers only with its name, port and version, and you enter the key yourself.

### 3.2. The Phone Cannot Find the Computer

When "No computer with MusicSync was found" appears after you tap **Find computer on the network**, check in order:

![Message when the phone cannot find the computer](images/phone-settings-not-found-en.png)

1. **The same Wi-Fi network.** The phone and the computer must be on the same home network. A guest network, a second router or mobile data on the phone will not work. The computer may be connected by cable to the same router.
2. **The computer is on and the program is running.** The **MusicSync Server** icon must be in the Windows tray (next to the clock, sometimes under the "^" arrow). If it is not there, start **MusicSync Server** from the Start menu.
3. **Search is allowed on the computer.** In the configuration window, **"Allow phone to find this PC on the local network"** is checked.
4. **Windows Firewall.** Setup adds the rules "MusicSync Server (TCP)" for the server port and "MusicSync Server (UDP 5223)" for private and public networks. When you change the port in the configuration window, the app offers to update the rule; agree, and confirm the Windows administrator prompt. If you declined, choose **Save** in that window again. If you use an antivirus with its own firewall, allow `MusicSyncServer.exe` to connect on the local network there.
5. **The router blocks traffic between devices** ("client isolation" / "AP isolation", common on guest networks and on some provider routers). Then search does not work, and usually the connection does not either: turn off isolation in the router settings or use Tailscale.

If search still does not work, enter the address manually (section 3.3). The configuration window on the computer shows the addresses to enter in the **Address for your phone** part (the **Copy address** button).

### Security Notes (Matching `AndroidManifest.xml`)
- **HTTP without TLS (`usesCleartextTraffic="true"`):** the app connects to the PC server over plain HTTP (an MVP without a TLS certificate). On a home Wi-Fi network the `X-Api-Key` header is sent unencrypted within the local network.
- **Using Tailscale is recommended:** if you want encrypted traffic (a WireGuard tunnel) or want to download tracks away from home without port forwarding on the router, install **Tailscale** on both the PC and the phone — all HTTP traffic then goes through the encrypted Tailscale network.
- **No backup of the key (`allowBackup="false"`):** the app stores the `X-Api-Key` key in Android `SecureStorage`, encrypted with the device's hardware keystore key. After moving the app to a new phone a backup could not decrypt the key anyway, so Auto Backup is turned off on purpose — on a new device, enter the server address and `X-Api-Key` again.

### 3.3. Entering the Address Manually (Local Network or Tailscale)

You enter the address manually when search does not work or when you connect from outside your home through Tailscale (search works only on the local network).

1. **On the PC:**
   - **Installed version:** the configuration window (tray icon → **Configuration…**) shows the **Access key**, the **Server port** (`5222` by default) and the list of addresses in the **Address for your phone** part: the home network address (for example `http://192.168.1.10:5222`) and, if Tailscale is running, the `http://100.x.y.z:5222` address. Setup adds the firewall rules itself, and the window offers to update them when you save another port. After a change of the port, enter the new address on the phone or scan the QR code again.
   - **Portable (ZIP) version or built from source:** set for example `"Port": 5222` and your `"ApiKey"` in `appsettings.Local.json`, open TCP port `5222` in Windows Firewall for the **Private** profile (or for the Tailscale interface) and look up the computer's IP address (`ipconfig` on the LAN, for example `192.168.1.10`, or the `100.x.y.z` address in the Tailscale app on Windows).
   - The firewall rules from Setup let in only devices from the local network (`LocalSubnet`). If the phone connects at home but not through Tailscale, add a Windows Firewall rule for `MusicSyncServer.exe` and TCP port `5222` with the Tailscale address range (`100.64.0.0/10`).
2. **Through Tailscale (recommended):**
   - Install [Tailscale](https://tailscale.com/download) on Windows and from Google Play on the Xiaomi phone.
   - Sign in on both devices with the same account.
   - Copy the computer's IPv4 address or MagicDNS name from the Tailscale admin panel (for example `http://100.64.0.12:5222`).
3. **In the MusicSync app on the phone:**
   - Open the **Settings** tab (at the bottom of the screen).
   - Enter the **Server address** (for example `http://192.168.1.10:5222` on the LAN or `http://100.64.0.12:5222` through Tailscale).
   - Enter the **Access key (X-Api-Key)** exactly the same as the **Access key** in the configuration window (portable version: `Server:ApiKey` on the PC).
   - Tap **Save**, then **Test connection** — the message should say that the connection works and show the server version and whether the `spotDL` engine (and optionally `Spotify Direct`) is available. The test also checks the key: a wrong or missing key has its own message, different from no connection.

## 4. Library, `.m3u8` Playlists, Offline Player and Android Auto

### 4.1. Where the Files Are

```text
Music/MusicSync/
├── All/              ← every playlist track once (shared library)
├── Road Trip.m3u8    ← a Spotify playlist: a list of "All/<file>" paths
├── Chill.m3u8
└── First Album.m3u8  ← an album or a single track: also a list of "All/<file>" paths
```

- **Spotify playlist** (an `open.spotify.com/playlist/…` link): tracks go to **`Music/MusicSync/All`**, and the playlist is the file **`Music/MusicSync/<Playlist name>.m3u8`**. A track that is on two playlists is stored in `All` once; both playlists point to it.
- **Two different tracks with the same artist and title** (for example the album version and a remaster) each have their own file; the second one has its Spotify ID in the name (`Artist - Title [id].mp3`), or a number when it comes from an album (`Artist - Title (2).mp3`).
- **Album or single track**: the files are downloaded into a folder in `Music/MusicSync`, and as soon as the download ends the app moves them into `All` and creates an `.m3u8` file, so they are in the MusicSync player at once. If you entered a folder name, the `.m3u8` file has that name. Without one, each album has its own entry named after the album, and a single track "Artist - Title". The emptied folder (`spotify-album-…` or `spotify-track-…` without your own name) can stay; you can delete it.
- **The same album downloaded again** without a folder name adds no second copies.
- **Old playlist folders** (from before playlist updates): at the first start of the new version the app moves their files into `All` and creates an `.m3u8` file with the same name for each folder. When you later share the same playlist from Spotify, its `.m3u8` replaces the old folder's file, without downloading the tracks again.

### 4.2. Updating Playlists

1. On the **Add playlist** tab, tap **Update playlists** (the PC must be on and reachable, as in section 3).
2. For each saved playlist the PC reads the current contents from Spotify (from tens of seconds to a few minutes per playlist), the phone downloads only the tracks missing from `All`, and rewrites the `.m3u8` file. If the update is interrupted, the next one continues it and does not download the saved tracks again.
3. **A track removed from the playlist in Spotify** disappears from its `.m3u8`, but the file **stays** in `Music/MusicSync/All`: an update never deletes tracks. The number of such tracks (not on any playlist) is shown on the **Add playlist** tab as "Tracks outside playlists: N". If you do not want them, delete them manually with a file manager.
4. **Renaming a playlist in Spotify** — after the update there is an `.m3u8` file with the new name, and the old one is gone.
5. If nothing changed (the same contents and order, no missing files), the app does not rewrite the `.m3u8` file.
6. **A track file deleted by hand** is downloaded again at the next update as long as the track is on a playlist in Spotify. To get rid of it for good, first remove the track from the playlist in Spotify and update, then delete the file. Albums and single tracks are not updated, so their deleted files do not come back by themselves; share the album again. The app looks for missing files only when it has access to music (section 1).

**Deleting a playlist from the phone.** On the **Add playlist** tab, tap **Delete** next to the playlist (or at the top of its view on the **Player** tab) and choose:

- **Delete playlist, keep tracks in All** — only the playlist and its `.m3u8` file go;
- **Also delete tracks that are in no other playlist** — the files of those tracks are deleted from `All` too. Tracks of other playlists and tracks in the playing queue stay. For files saved by an earlier installation Android asks for your permission first.

The playlist in Spotify does not change. The same button deletes an album or a single track.

**Automatically once a day.** Without touching the button, the app updates the playlists itself once a day in the background (also when it is closed), if the phone has any network:

- Switch: the **Settings** tab (at the bottom of the screen) → the **Playlists** section → "Update playlists automatically once a day" (on by default). Below it, the date and result of the last automatic update.
- When the PC is off or the phone is away from home (without Tailscale), the app shows nothing and tries again later (first after about 30 min).
- When something changed, a notification "MusicSync — playlists updated" arrives, for example `Road Trip: +3, −1`. No changes — no notification. On Android 13+ the notification permission is needed (section 1).
- On Xiaomi the background job works reliably only with **Autostart** and the **No restrictions** battery setting (section 2); without them HyperOS can postpone it by many hours.
- After an automatic update, refresh the player's library (section 4.3), as after the button.

### 4.3. Which Players Read `.m3u8` Playlists

An `.m3u8` file is an ordinary text file (UTF-8) with paths **relative** to `All/`, so the player must be able to read playlists from files, not only its own playlists. The most important thing is whether, after an update, the player reads the new version of the file itself or keeps its own copy from the import.

| Player | How to add MusicSync playlists | After a playlist update | Android Auto |
|--------|--------------------------------|-------------------------|--------------|
| **Poweramp** | Settings → Library → Music folders: check `Music/MusicSync` (with subfolders). `.m3u8` files from those folders show under **Playlists**. | A rescan (automatic when files change, or manual: Library → Rescan) reads the new contents. | Yes — Playlists in the player menu in the car. |
| **VLC** | Library → add the `Music/MusicSync` folder (or all of `Music`). `.m3u8` files show in the **Playlists** tab; you can also open an `.m3u8` file from the VLC folder browser. | Refreshing the library (pull down, or menu → Refresh) reads the new contents. | Yes — playlists and folders in the VLC menu in Android Auto. |
| **Musicolet** (checked: 6.14.1, 2026-12-05) | **Playlists** tab → **External playlists** → in the system file picker open `Music/MusicSync/<Name>.m3u8` → **Play**. Musicolet reads the `All/…` paths from the file (no import). Do not choose "Add to Musicolet playlist" if the list should update — that is a copy. | The file is read every time it is opened, so after an update it is enough to open it again (behaviour after an update not checked on the phone). | Probably through the Musicolet queue / lists — not checked in the car. |

Player behaviour depends on the player version; a test checklist and blank results table for external players are in [TESTING_DEVICE.md](TESTING_DEVICE.md) (section F and the results tables). If you test another player, you can record the result there.

### 4.4. Android Auto

**MusicSync as the player in the car.** The built-in player is an Android Auto media app: the car shows **Recently played**, **Playlists** (each with its tracks) and **All tracks**, search works, and a choice plays through the same queue as on the phone. Refreshing the library is not needed — after **Update playlists** the car sees the new contents the next time the list is opened.

Android Auto shows only apps from the Play Store unless you turn on **Unknown sources** (MusicSync is installed from an APK file):

1. On the phone, open the Android Auto settings (**Settings → Connected devices → Connection preferences → Android Auto**; on HyperOS you can also type "Android Auto" in the settings search).
2. Scroll to the bottom and tap **Version** several times (about 10) until you are asked to turn on developer settings → **OK**.
3. Menu (three dots at the top) → **Developer settings** → check **Unknown sources**.
4. Go back to the Android Auto settings → **Customise launcher** and make sure **MusicSync** is checked.
5. Disconnect and reconnect the car; MusicSync is in the Android Auto launcher next to the other players.

The **Unknown sources** setting applies only to Android Auto and stays after an app update. If MusicSync still does not show in the car after turning it on, force stop Android Auto (Settings → Apps → Android Auto → Force stop) and connect the car again.

**An external player in the car** (Poweramp, VLC, Musicolet with `.m3u8` files):

1. The player must be on the **Android Auto** app list in the phone settings (**Settings → Connected devices → Connection preferences → Android Auto → Customise launcher**) and must have access to audio files.
2. Android Auto shows what the player reports as its library — `.m3u8` playlists are visible in the car only when they are visible in the player on the phone. First add the folder / import the playlists **on the phone**, then connect the car.
3. After **Update playlists**, refresh the player's library on the phone (in Musicolet, open the `.m3u8` file again) before you drive off — there is usually no rescan option in the car.
4. If a new track is already in `Music/MusicSync/All` but does not show in the car, start a library rescan in the player (most apps detect `MediaStore` changes by themselves after the write finishes).

## 5. Quick Troubleshooting

- **"Could not connect to the PC server"** — check that MusicSync Server is running on the PC (tray icon; portable version: `MusicSync.PcServer`), that the address and port match the configuration window (portable version: `"Port": 5222` in `appsettings.Local.json`, the server then listens on `0.0.0.0`), that Windows Firewall does not block the port, and that both devices are on the same Wi-Fi network or signed in to the same tailnet. Easiest: **Find computer on the network** (section 3.1).
- **"Access denied (401)"** — the key on the **Settings** screen does not match the **Access key** in the configuration window on the PC (portable version: `Server:ApiKey` in `appsettings.Local.json`). After **Generate new** on the computer, the new key must be entered on the phone.
- **The playlist in the player has the old contents after "Update playlists"** — refresh the player's library; in Musicolet, open the `.m3u8` file again through External playlists (section 4.3).
- **The playlist is empty or tracks do not play** — the player does not see the `Music/MusicSync/All` folder (add it to the library) or does not support relative paths in `.m3u8`; check that the files are in `All` (file manager).
- **A track is still on the phone although I removed it from the playlist in Spotify** — that is intended: the track disappears from the `.m3u8`, the file stays in `All` (section 4.2).
- **A track I deleted in the file manager is back** — it is still on a playlist in Spotify, so the update downloaded it again (section 4.2, point 6).
- **"spotDL: unavailable" in the connection test** — one of the programs (`spotdl`, `yt-dlp`, `ffmpeg`) is missing on the PC. The server downloads them itself at startup; right after installation, wait a few minutes and check again. The tool state is shown in the configuration window in the **Server and engines status** part (the **Update tools** button). The installed version keeps them in `%LOCALAPPDATA%\MusicSync\tools`, the portable version in `tools/` next to the server or in `PATH`.
