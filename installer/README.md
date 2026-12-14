# MusicSync Server Installer

**English** | [Polski](README.pl.md)

`MusicSync-Server-Setup.exe` installs the Windows tray app (`MusicSyncServer.exe`) together with a
self-contained .NET runtime, so the computer does not need the .NET SDK or runtime.

## What Setup Does

- copies the app to `%ProgramFiles%\MusicSync Server` and adds a `MusicSync Server` shortcut to the Start menu
  (optionally to the desktop),
- adds firewall rules only for `MusicSyncServer.exe`: inbound TCP 5222 (API) and UDP 5223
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
