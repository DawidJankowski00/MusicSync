# Instalator MusicSync Server

[English](README.md) | **Polski**

`MusicSync-Server-Setup.exe` instaluje aplikację w zasobniku Windows (`MusicSyncServer.exe`) wraz z
samodzielnym środowiskiem .NET, więc na komputerze nie trzeba instalować .NET SDK ani runtime.

## Co robi instalator

- kopiuje aplikację do `%ProgramFiles%\MusicSync Server` i dodaje skrót `MusicSync Server` w menu Start
  (opcjonalnie na pulpicie),
- dodaje reguły zapory tylko dla `MusicSyncServer.exe`: przychodzące TCP 5222 (API) i UDP 5223
  (wyszukiwanie w sieci lokalnej), profile prywatny i publiczny, `LocalSubnet`,
- ustawia autostart w `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` dla użytkownika, który
  rozpoczął instalację, i uruchamia program po zakończeniu,
- przy pierwszym uruchomieniu generuje klucz API w `%APPDATA%\MusicSync\appsettings.Local.json` i
  wskazuje `%LOCALAPPDATA%\MusicSync\tools` jako katalog narzędzi. Istniejący klucz jest zachowywany
  przy aktualizacji,
- przy aktualizacji zamyka działającą aplikację przed podmianą plików i nie usuwa danych użytkownika,
- przy odinstalowaniu usuwa reguły zapory i autostart, a następnie pyta, czy usunąć konfigurację oraz
  pobrane pliki z `%APPDATA%\MusicSync` i `%LOCALAPPDATA%\MusicSync` (domyślnie zostawia dane).

Instalator jest po angielsku, a na polskim Windows po polsku.

## Budowanie lokalne

Wymagania: .NET SDK 10 oraz Inno Setup 6 (`ISCC.exe` w PATH albo w domyślnym katalogu instalacji).

```powershell
.\installer\build-installer.ps1
.\installer\build-installer.ps1 -Version 1.4.0
```

Wynik: `installer\dist\MusicSync-Server-Setup.exe`. Skrypt publikuje `src/MusicSync.PcTray` jako
`win-x64 --self-contained` i przekazuje wersję do Inno Setup.

## Test ręczny (Windows Sandbox albo czysty profil)

1. Zainstaluj `MusicSync-Server-Setup.exe` i sprawdź, czy otworzyło się okno konfiguracji z kluczem.
2. Sprawdź reguły:

   ```powershell
   Get-NetFirewallRule -DisplayName 'MusicSync Server*' |
       Format-Table DisplayName, Enabled, Profile, Direction, Action
   ```

3. Sprawdź autostart:

   ```powershell
   Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' MusicSyncServer
   ```

4. Zrestartuj komputer i sprawdź, czy ikona MusicSync Server działa w zasobniku.
5. Odinstaluj program i sprawdź, czy reguły zapory oraz wpis autostartu zniknęły, a pytanie o dane
   użytkownika działa.

Test ręczny nie jest wykonywany przez zwykłe `dotnet test`; nie instaluj programu na swoim głównym
profilu użytkownika tylko po to, żeby sprawdzić instalator. Używaj Windows Sandbox albo osobnego profilu.
