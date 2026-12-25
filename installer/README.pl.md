# Instalator MusicSync Server

[English](README.md) | **Polski**

`MusicSync-Server-Setup.exe` instaluje aplikację w zasobniku Windows (`MusicSyncServer.exe`) wraz z
samodzielnym środowiskiem .NET, więc na komputerze nie trzeba instalować .NET SDK ani runtime.

## Co robi instalator

- kopiuje aplikację do `%ProgramFiles%\MusicSync Server` i dodaje skrót `MusicSync Server` w menu Start
  (opcjonalnie na pulpicie),
- dodaje reguły zapory tylko dla `MusicSyncServer.exe`: przychodzące TCP na porcie serwera
  z ustawień użytkownika (API, domyślnie 5222) i UDP 5223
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

## Aktualizacje

Aplikacja w zasobniku sprawdza najnowsze stabilne wydanie tego repozytorium na GitHubie przy starcie, a potem raz
dziennie (anonimowo, bez konta). Wersje testowe i szkice nie są proponowane, a lokalny build (wersja 0.0.0) nigdy nie
sprawdza. Ustawienie „Sprawdzaj aktualizacje automatycznie” w oknie konfiguracji wyłącza codzienne sprawdzanie;
przycisk „Sprawdź aktualizacje” sprawdza od razu.

Gdy jest nowsza wersja, zasobnik pokazuje powiadomienie i pozycję menu „Aktualizuj do X.Y.Z”, a okno konfiguracji
przycisk „Zainstaluj aktualizację X.Y.Z”. Jedno kliknięcie:

1. pobiera `MusicSync-Server-Setup.exe` z wydania do `%LOCALAPPDATA%\MusicSync\updates`; plik zostaje tylko wtedy,
   gdy pochodzi z GitHuba przez HTTPS, a jego rozmiar i SHA-256 zgadzają się z `SHA256SUMS.txt` wydania,
2. uruchamia go z `/SILENT /SUPPRESSMSGBOXES /NORESTART /UPDATE=1` (Windows pyta o uprawnienia administratora, jak przy
   zwykłej instalacji) i zamyka aplikację,
3. instalator podmienia pliki programu, odnawia reguły zapory (dla portu ustawionego w aplikacji), zostawia bez zmian wybór autostartu, konfigurację
   w `%APPDATA%\MusicSync` i narzędzia w `%LOCALAPPDATA%\MusicSync`, po czym uruchamia aplikację ponownie;
   powiadomienie pokazuje nową wersję.

Jeśli pobrany plik się nie zgadza albo okno uprawnień zostanie odrzucone, nic nie jest instalowane, a aplikacja
działa dalej; powód widać w zasobniku i w oknie konfiguracji. Dziennik instalatora z aktualizacji to
`%LOCALAPPDATA%\MusicSync\logs\update-setup.log`.

Do ręcznego testu z udawanym serwerem wydań na tym komputerze ustaw przed uruchomieniem aplikacji zmienną środowiskową
`MUSICSYNC_UPDATE_TEST_API` na jego adres (np. `http://127.0.0.1:8765`); adresy spoza tego komputera są pomijane.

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
