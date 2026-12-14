# MusicSync.PcServer — uruchomienie lokalne

Serwer na PC z Windows: przyjmuje od telefonu link do playlisty Spotify, pobiera utwory domyślnym
silnikiem **spotDL** (Silnik 1: metadane ze Spotify, dźwięk z YouTube przez yt-dlp, konwersja FFmpeg,
tagi ID3) i udostępnia gotowe pliki MP3 przez HTTP.

## Wymagania

- .NET SDK zgodny z `global.json` (w katalogu głównym repozytorium).
- Python 3.10+ i spotDL: `pip install spotdl` (program `spotdl` musi być w `PATH`).
- yt-dlp i FFmpeg: w `PATH` albo w folderze `tools/` obok serwera (`tools/yt-dlp.exe`,
  `tools/ffmpeg/bin/ffmpeg.exe`). `GET /api/health` zgłasza spotDL jako dostępny tylko wtedy, gdy są wszystkie trzy.

## Konfiguracja

Utwórz `appsettings.Local.json` w tym folderze (plik jest ignorowany przez gita, bo zawiera klucz API):

```json
{
  "Server": {
    "ApiKey": "wpisz-długi-losowy-klucz",
    "Port": 5222
  }
}
```

- Bez `Server:ApiKey` serwer nie startuje.
- `Server:Port` ustawia port i nasłuch na wszystkich interfejsach, żeby telefon w sieci LAN mógł się połączyć.
  Bez niego `dotnet run` używa `http://localhost:5222` z `Properties/launchSettings.json` (tylko ten komputer).
- `Server:WorkDirectory`: folder roboczy zadań (domyślnie `downloads/` obok serwera).

Silnik spotDL działa bez dodatkowych ustawień. W razie potrzeby sekcja `SpotDl` nadpisuje domyślne wartości:

```json
{
  "SpotDl": {
    "ExecutablePath": "C:\\Python312\\Scripts\\spotdl.exe",
    "FfmpegPath": "C:\\ffmpeg\\bin\\ffmpeg.exe",
    "OutputTemplate": "{artist} - {title}.{output-ext}"
  }
}
```

Bez `ExecutablePath` serwer używa `tools/spotdl.exe`, a jeśli go nie ma — `spotdl` z `PATH`.
Bez `FfmpegPath` przekazuje spotDL FFmpeg z `tools/` (gdy tam jest), w przeciwnym razie spotDL szuka go sam.

## Uruchomienie

```powershell
dotnet run --project src/MusicSync.PcServer
```

Następnie otwórz [`MusicSync.PcServer.http`](MusicSync.PcServer.http) w Visual Studio, VS Code (rozszerzenie
REST Client) albo Riderze, wpisz `@apiKey` i `@playlistUrl` i wyślij po kolei:

1. `GET /api/health`: `spotDlAvailable` musi być `true`. Jeśli jest `false`, brakuje spotdl, yt-dlp albo FFmpeg.
2. `POST /api/jobs`: odpowiedź `202` z `jobId`.
3. `GET /api/jobs/{jobId}`: powtarzaj do statusu `completed`. Lista `files` zawiera nazwy, rozmiary i SHA-256 plików.
4. `GET /api/jobs/{jobId}/files/{nazwa}`: pobranie MP3. Tytuł i wykonawcę widać we właściwościach pliku
   (tagi ID3 zapisuje spotDL).
5. `DELETE /api/jobs/{jobId}`: usunięcie plików zadania z serwera.

## Testy

```powershell
dotnet test tests/MusicSync.PcServer.Tests
```

Testy w `tests/MusicSync.PcServer.Tests/E2E`:

- `SpotDlPipelineTests` przechodzą cały przebieg na prawdziwym serwerze z udawanym `spotdl` (skrypt PowerShell),
  bez sieci.
- `SpotDlRealE2ETests` uruchamia prawdziwy spotDL i pobiera playlistę z internetu. Jest pomijany, dopóki nie ustawisz:

```powershell
$env:MUSICSYNC_E2E_PLAYLIST_URL = "https://open.spotify.com/playlist/<publiczna playlista z 3 utworami>"
$env:MUSICSYNC_E2E_SPOTDL = "C:\pełna\ścieżka\spotdl.exe"   # opcjonalnie, gdy spotdl nie jest w PATH
dotnet test tests/MusicSync.PcServer.Tests --filter "FullyQualifiedName~SpotDlRealE2ETests"
```

Pliki testu trafiają do folderu tymczasowego i są usuwane po teście. spotDL może utworzyć własną pamięć
podręczną w profilu użytkownika (`.spotdl`).

## Web configuration (/admin)

The server has a web configuration page at `http://<server>:<port>/admin`, protected by an owner password
that is separate from the phone API keys (a phone key never opens `/admin`, the admin cookie never opens `/api`).

- **First use:** while no password is set, the server prints a one-time setup code in its log
  (`One-time setup code: …`). Open `/admin`, enter the code and choose a password (at least 10 characters).
  The password is stored as a salted PBKDF2-SHA256 hash in `admin.json` next to `appsettings.Local.json`.
- **Lockout:** 5 failed attempts from one address (or 20 from all addresses together) within 15 minutes
  lock the login for 15 minutes.
- **Forgotten password:** create an empty file `reset-admin-password` in the config folder (next to
  `appsettings.Local.json`) and restart the server; the file is deleted and a new setup code is printed.
  Alternatively start the server once with the environment variable `MUSICSYNC_ADMIN_RESET=1` and remove the
  variable afterwards (while it is set, every start clears the password). A reset signs out every browser.
