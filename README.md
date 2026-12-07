# MusicSync

Prywatna aplikacja do pobierania muzyki ze Spotify na komputerze PC z Windows (`MusicSync.PcServer`) i automatycznego zapisywania gotowych plików MP3 na telefonie z Androidem (`MusicSync.AndroidApp`) do folderu `Music/MusicSync/{folder}` przez `MediaStore` — gotowych do odtwarzania offline w samochodzie przez Android Auto.

## Jak to działa w skrócie

1. Na telefonie w aplikacji Spotify klikasz **Udostępnij → MusicSync** (albo wklejasz link playlisty, albumu lub utworu na zakładce **Dodaj playlistę**).
2. Telefon wysyła zlecenie HTTP (`POST /api/jobs`) na Twój serwer PC w sieci lokalnej LAN lub przez Tailscale.
3. Serwer PC pobiera i konwertuje utwory do MP3 (z tagami ID3), a telefon po zakończeniu ściąga gotowe pliki, sprawdza sumę SHA-256 i zapisuje je przez `MediaStore` w `Music/MusicSync/{folder}` (z automatyczną deduplikacją).
4. **Playlisty** Spotify są „żywe”: utwory leżą raz we wspólnej bibliotece `Music/MusicSync/All`, a każda playlista to plik `Music/MusicSync/<Nazwa>.m3u8`. Przycisk **Aktualizuj playlisty** pobiera tylko nowe utwory i przepisuje `.m3u8`; utwory usunięte z playlisty w Spotify znikają z `.m3u8`, ale zostają w `All`. Szczegóły: [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md#aktualizacja-playlist-biblioteka-all-i-pliki-m3u8), odtwarzacze czytające `.m3u8`: [`docs/SETUP_XIAOMI.md`](docs/SETUP_XIAOMI.md).
5. **Odtwarzacz** jest wbudowany: zakładka **Odtwarzacz** (ekran startowy) pokazuje playlisty, ostatnio odtwarzane i wyszukiwarkę, gra offline w tle z powiadomieniem i sterowaniem na ekranie blokady, pozwala wybrać wyjście dźwięku (głośnik, słuchawki, Bluetooth) i działa w samochodzie jako aplikacja **Android Auto** (po włączeniu „Nieznanych źródeł” w Android Auto). Zewnętrzny odtwarzacz nie jest potrzebny, choć pliki `.m3u8` nadal w nich działają. Szczegóły: [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md#odtwarzacz-media3-android-auto-wyjście-dźwięku), konfiguracja auta: [`docs/SETUP_XIAOMI.md`](docs/SETUP_XIAOMI.md#44-android-auto).
6. **Narzędzia** (`yt-dlp`, `spotDL`) serwer PC aktualizuje sam raz na dobę (`Tools:AutoUpdate`), czekając na zakończenie trwających pobrań. Przycisk **Aktualizuj narzędzia** na telefonie dalej działa i nie dubluje przebiegu.

## Wymagania

### Serwer PC (`MusicSync.PcServer`)
- **System:** Windows (paczka wydaniowa `PcServer-win-x64.zip` jest self-contained i nie wymaga osobnego .NET Runtime).
- **Budowanie ze źródeł:** .NET SDK zgodny z [`global.json`](global.json) (`10.0.401`).
- **Silnik 1 (`spotDl`, domyślny):**
  - Python 3.10+ oraz [`spotdl`](https://github.com/spotDL/spotify-downloader): `pip install spotdl` (w `PATH` lub `tools/spotdl.exe`),
  - `yt-dlp` oraz `FFmpeg` (w `PATH` albo w podfolderze `tools/`, np. `tools/yt-dlp.exe` i `tools/ffmpeg/bin/ffmpeg.exe`).
  - `GET /api/health` zgłasza `spotDlAvailable: true` tylko wtedy, gdy dostępne są wszystkie trzy narzędzia (`yt-dlp`, `ffmpeg`, `spotdl`).
  - Serwer sam uruchamia `yt-dlp -U` i `pip install -U spotdl` raz na dobę (sekcja `Tools:AutoUpdate`, domyślnie 24 h, pierwsza próba 5 min po starcie). Automatyczna aktualizacja czeka na zakończenie zadań pobierania; wynik widać w logu i `GET /api/tools/update/status`.
- **Silnik 2 (`spotifyDirect`, opcjonalny):**
  - lokalny klient oparty na `librespot` / Zotify (`SpotifyDirect:ExecutablePath`) i plik poświadczeń (`SpotifyDirect:CredentialsPath`).

### Aplikacja Android (`MusicSync.AndroidApp`)
- Telefon z **Androidem 10+** (API 29+, `SupportedOSPlatformVersion=29.0`).
- Zainstalowany plik `MusicSync.apk` (z GitHub Releases lub zbudowany z `net10.0-android`).
- Szczegółowa konfiguracja telefonu Xiaomi (HyperOS/MIUI), sieci/Tailscale i odtwarzacza pod Android Auto: [`docs/SETUP_XIAOMI.md`](docs/SETUP_XIAOMI.md).

## Szybki start

### Wariant A: gotowe wydanie z GitHub Releases (`PcServer-win-x64.zip`)

1. Pobierz `PcServer-win-x64.zip` i `MusicSync.apk` z sekcji **Releases** repozytorium.
2. Rozpakuj `PcServer-win-x64.zip` do wybranego folderu na PC (np. `C:\MusicSync`).
3. W tym samym folderze utwórz plik `appsettings.Local.json` (patrz przykład poniżej) z własnym długim kluczem `Server:ApiKey` i ustawionym `Server:Port`.
4. Upewnij się, że w `PATH` (lub w `tools/` obok `MusicSync.PcServer.exe`) znajdują się `spotdl`, `yt-dlp` i `ffmpeg`.
5. Uruchom `.\MusicSync.PcServer.exe` w PowerShellu.

### Wariant B: uruchomienie lub publikacja ze źródeł

```powershell
# Uruchomienie bezpośrednio z kodu (appsettings.Local.json w src/MusicSync.PcServer/)
dotnet run --project src/MusicSync.PcServer

# Albo publikacja do czystego folderu produkcyjnego:
dotnet publish src/MusicSync.PcServer/MusicSync.PcServer.csproj -c Release -r win-x64 --self-contained -o C:\MusicSync
```

Skopiuj lub utwórz `appsettings.Local.json` w folderze docelowym (obok `MusicSync.PcServer.exe`), następnie uruchom serwer:

```powershell
Set-Location C:\MusicSync
.\MusicSync.PcServer.exe
```

### Weryfikacja działania serwera

```powershell
# 1. Publiczny check dostępności silników (bez nagłówka X-Api-Key)
Invoke-RestMethod -Uri "http://127.0.0.1:5222/api/health"

# 2. Sprawdzenie autoryzacji X-Api-Key (bez klucza powinno zwrócić 401; z kluczem i losowym GUID -> 404)
Invoke-WebRequest -Uri "http://127.0.0.1:5222/api/jobs/00000000-0000-0000-0000-000000000001" `
  -Headers @{ "X-Api-Key" = "wpisz-dlugi-losowy-klucz-min-32-znaki" }
```

## Przykład `appsettings.Local.json`

Plik `appsettings.Local.json` jest ignorowany przez gita (`.gitignore`) i nadpisuje ustawienia z `appsettings.json` (`AddLocalMusicSyncSettings`). **Bez niepustego `Server:ApiKey` serwer odmawia startu.**

<!-- config:appsettings.Local.json -->
```json
{
  "Server": {
    "ApiKey": "wpisz-dlugi-losowy-klucz-min-32-znaki",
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

Najważniejsze pola:
- `Server:ApiKey` — wymagany sekret wysyłany z telefonu w nagłówku `X-Api-Key`.
- `Server:Port` — po ustawieniu (np. `5222`) serwer nasłuchuje na `http://0.0.0.0:5222`, dzięki czemu telefon w sieci LAN lub Tailscale może się połączyć. Bez tego pola Kestrel używa domyślnej konfiguracji lokalnej z `Properties/launchSettings.json` (`http://localhost:5222`).
- `Server:WorkDirectory` — katalog roboczy zadań na PC (domyślnie `downloads/` obok pliku wykonywalnego).
- `SpotDl` — opcjonalnie pozwala wskazać jawne `ExecutablePath` i `FfmpegPath` zamiast automatycznego wykrywania z `tools/` i `PATH`.
- `Tools:AutoUpdate` — automatyczna aktualizacja `yt-dlp` i `spotDL`: `Enabled` (domyślnie `true`), `IntervalMinutes` (domyślnie `1440` = 24 h) i `StartupDelayMinutes` (domyślnie `5`). Wartości `IntervalMinutes <= 0` albo `StartupDelayMinutes < 0` zatrzymują start serwera. `Enabled: false` wyłącza tylko harmonogram — ręczne `POST /api/tools/update` dalej działa.
- `SpotifyDirect` — konfiguracja drugiego silnika (opcjonalna).

## Różnice między silnikami (`spotDl` vs `spotifyDirect`)

| Cecha | Silnik 1: `spotDl` (domyślny) | Silnik 2: `spotifyDirect` |
| --- | --- | --- |
| Źródło audio | Metadane ze Spotify, dźwięk z YouTube przez `yt-dlp` + konwersja `FFmpeg` (z tagami ID3) | Bezpośredni strumień przez klienta opartego na `librespot` (np. Zotify) |
| Wymagana konfiguracja | `spotdl`, `yt-dlp`, `ffmpeg` w `tools/` lub `PATH` | Skonfigurowane `SpotifyDirect:ExecutablePath` oraz istniejący plik `SpotifyDirect:CredentialsPath` w `appsettings.Local.json` |
| Ograniczenie tempa (rate limit) | Obsługiwane po stronie spotDL / yt-dlp | Wbudowany `RateLimiter`: pojedyncze utwory z losowym odstępem `MinDelaySeconds`–`MaxDelaySeconds` (domyślnie `3–8 s`, bez równoległego spamu) |
| Dostępność w aplikacji | Zawsze dostępny w UI jako domyślny; stan zgłaszany przez `spotDlAvailable` w `GET /api/health` | Przełącznik **Spotify Direct zamiast spotDL** w aplikacji aktywuje się tylko wtedy, gdy `GET /api/health` zwróci `"spotifyDirectAvailable": true` |

## Testy i wydania CI

Uruchomienie testów po stronie .NET (bez potrzeby budowania APK):

```powershell
dotnet test tests/MusicSync.Shared.Tests
dotnet test tests/MusicSync.PcServer.Tests
dotnet test tests/MusicSync.AndroidApp.Tests
dotnet test tests/MusicSync.Repository.Tests
```

Automatyczne wydanie w GitHub Actions ([`.github/workflows/release.yml`](.github/workflows/release.yml)) uruchamia się dla tagów `v*` (np. `v1.0.0`): buduje i pakuje `PcServer-win-x64.zip` (pilnując braku `appsettings.Local.json` i kluczy) oraz podpisuje `MusicSync.apk` przy użyciu sekretów repozytorium. Do wydania dołącza `SHA256SUMS.txt`.

Aplikacja na telefonie sama sprawdza najnowsze wydanie (**Ustawienia → Aktualizacja aplikacji**, opcjonalnie przy starcie najwyżej raz dziennie), pobiera `MusicSync.apk`, weryfikuje sumę SHA-256 z `SHA256SUMS.txt` i otwiera systemowy instalator. Tagi z sufiksem (`v1.3.0-rc1`) i wydania oznaczone jako pre-release są pomijane. Dane aplikacji zostają, jeśli nowa wersja jest podpisana tym samym kluczem; przejście z wersji zbudowanej lokalnie (klucz debug) wymaga jednorazowego odinstalowania — szczegóły w [`docs/SETUP_XIAOMI.md`](docs/SETUP_XIAOMI.md#11-aktualizacja-aplikacji-z-github-releases).

## Pozostałe dokumenty

- [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) — architektura rozwiązania, przepływ danych, kontrakt REST + przykłady JSON, aktualizacja playlist (biblioteka `All` + `.m3u8`), wbudowany odtwarzacz (Media3, drzewo Android Auto, historia, wyjście dźwięku), dopisywanie nowego `IDownloadProvider`.
- [`docs/SETUP_XIAOMI.md`](docs/SETUP_XIAOMI.md) — konfiguracja Xiaomi (Autostart, bateria **Bez ograniczeń**), sieć/Tailscale, bezpieczeństwo HTTP, playlisty `.m3u8` w odtwarzaczach (Poweramp, VLC, Musicolet), odtwarzanie w tle i Android Auto („Nieznane źródła”).
- [`docs/TESTING_DEVICE.md`](docs/TESTING_DEVICE.md) — test na telefonie i w Android Auto: zapora Windows, Tailscale, checklisty (w tym aktualizacja playlist i wbudowany odtwarzacz) i tabele wyników.
- [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) i [`LICENSE`](LICENSE) — licencje bibliotek oraz narzędzi zewnętrznych.
