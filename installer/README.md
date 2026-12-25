# MusicSync Server Installer

**English** | [Polski](README.pl.md)

`MusicSync-Server-Setup.exe` installs the Windows tray app (`MusicSyncServer.exe`) together with a
self-contained .NET runtime, so the computer does not need the .NET SDK or runtime.

## What Setup Does

- copies the app to `%ProgramFiles%\MusicSync Server` and adds a `MusicSync Server` shortcut to the Start menu
  (optionally to the desktop),
- adds firewall rules only for `MusicSyncServer.exe`: inbound TCP on the server port
  from the user's settings (API, 5222 by default) and UDP 5223
  (local network discovery), private and public profiles, `LocalSubnet`,
- sets autostart in `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` for the user who
  started Setup, and starts the program when it finishes,
- at the first run, generates an API key in `%APPDATA%\MusicSync\appsettings.Local.json` and
  sets `%LOCALAPPDATA%\MusicSync\tools` as the tools folder. An existing key is kept
  on upgrade,
- on upgrade, closes the running app before replacing files and does not delete user data,
- on uninstall, removes the firewall rules and autostart, then asks whether to delete the configuration and
  the downloaded files in `%APPDATA%\MusicSync` and `%LOCALAPPDATA%\MusicSync` (keeps the data by default).

Setup is in English, or in Polish on a Polish Windows.

## Updates

The tray app checks the latest stable release of this repository on GitHub when it starts and then once a day
(anonymously, without an account). Pre-releases and drafts are never offered, and a local build (version 0.0.0)
never checks. The setting "Check for updates automatically" in the configuration window turns the daily check off;
"Check for updates" there checks at once.

When a newer version exists, the tray shows a notification and the menu item "Update to X.Y.Z"; the configuration
window shows "Install update X.Y.Z". One click:

1. downloads `MusicSync-Server-Setup.exe` from the release into `%LOCALAPPDATA%\MusicSync\updates`; the file is kept
   only when it comes from GitHub over HTTPS and its size and SHA-256 match `SHA256SUMS.txt` of the release,
2. starts it with `/SILENT /SUPPRESSMSGBOXES /NORESTART /UPDATE=1` (Windows asks for administrator rights, as in a
   normal installation) and closes the app,
3. Setup replaces the program files, renews the firewall rules (for the port set in the app), leaves the autostart choice, the configuration in
   `%APPDATA%\MusicSync` and the tools in `%LOCALAPPDATA%\MusicSync` as they are, and starts the app again; a
   notification shows the new version.

If the download does not match or the administrator prompt is declined, nothing is installed and the app keeps
running; the reason is shown in the tray and in the configuration window. The Setup log of the update is
`%LOCALAPPDATA%\MusicSync\logs\update-setup.log`.

For a manual test against a fake release server on this computer, set the environment variable
`MUSICSYNC_UPDATE_TEST_API` to its address (for example `http://127.0.0.1:8765`) before starting the app; other
addresses than this computer are ignored.

## Building Locally

Requirements: .NET SDK 10 and Inno Setup 6 (`ISCC.exe` on PATH or in the default install folder).

```powershell
.\installer\build-installer.ps1
.\installer\build-installer.ps1 -Version 1.4.0
```

Output: `installer\dist\MusicSync-Server-Setup.exe`. The script publishes `src/MusicSync.PcTray` as
`win-x64 --self-contained` and passes the version to Inno Setup.

## Manual Test (Windows Sandbox or a Clean Profile)

1. Install `MusicSync-Server-Setup.exe` and check that the configuration window with the key opened.
2. Check the rules:

   ```powershell
   Get-NetFirewallRule -DisplayName 'MusicSync Server*' |
       Format-Table DisplayName, Enabled, Profile, Direction, Action
   ```

3. Check autostart:

   ```powershell
   Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' MusicSyncServer
   ```

4. Restart the computer and check that the MusicSync Server icon is running in the tray.
5. Uninstall the program and check that the firewall rules and the autostart entry are gone, and that the
   question about user data works.

The manual test is not run by a plain `dotnet test`; do not install the program in your primary user
profile just to check the installer. Use Windows Sandbox or a separate profile.
