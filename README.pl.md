# MusicSync

[English](README.md) | **Polski**

Narzędzie self-hosted do użytku osobistego do pobierania muzyki ze Spotify na komputerze PC z Windows (`MusicSync.PcServer`) i automatycznego zapisywania gotowych plików MP3 na telefonie z Androidem (`MusicSync.AndroidApp`) do folderu `Music/MusicSync/{folder}` przez `MediaStore` — gotowych do odtwarzania offline w samochodzie przez Android Auto.

## Instalacja w 5 minut

Potrzebujesz komputera z Windows 10 lub 11 i telefonu z Androidem 10 lub nowszym, **w tej samej sieci Wi-Fi**. Nie trzeba niczego wpisywać w konsoli.

### Komputer

1. Otwórz stronę **Releases** tego repozytorium i pobierz najnowszy plik **`MusicSync-Server-Setup.exe`**.
2. Uruchom pobrany plik. Windows może pokazać niebieskie okno **„System Windows ochronił ten komputer”**. Instalator nie ma płatnego podpisu cyfrowego, dlatego Windows go nie zna. Kliknij **Więcej informacji**, sprawdź, że nazwa aplikacji to `MusicSync-Server-Setup.exe`, i kliknij **Uruchom mimo to**.
3. Zgódź się na zmiany na komputerze (okno administratora). Instalator jest potrzebny raz: dodaje program do menu Start i otwiera dla niego zaporę Windows tylko w sieci lokalnej.
4. Zostaw zaznaczone **„Uruchamiaj MusicSync Server po zalogowaniu do Windows”** i kliknij **Zainstaluj**.
5. Po instalacji otworzy się okno **MusicSync — konfiguracja**. W polu **Klucz dostępu** jest już wygenerowany klucz. Zostaw to okno otwarte.

![Okno konfiguracji MusicSync na komputerze](docs/images/pc-configuration-window-pl.png)

Program działa w tle jako ikona **MusicSync Server** w zasobniku (obok zegara). Okno konfiguracji otworzysz ponownie z menu tej ikony: **Konfiguracja…**. Programy do pobierania muzyki (`yt-dlp`, `FFmpeg`, `spotDL`) serwer pobiera sam przy pierwszym uruchomieniu, co może potrwać kilka minut.

### Telefon

1. Na tej samej stronie **Releases** pobierz na telefonie plik **`MusicSync.apk`** i otwórz go. Android zapyta o zgodę na instalowanie aplikacji z przeglądarki lub menedżera plików: zezwól i zainstaluj.
2. Otwórz MusicSync i przejdź do zakładki **Ustawienia** (na dole ekranu).
3. Dotknij **Znajdź komputer w sieci**. Po kilku sekundach pojawi się nazwa Twojego komputera z adresem. Dotknij jej: adres wpisze się sam, a kursor przejdzie do pola klucza.
4. Przepisz **klucz** z okna konfiguracji na komputerze dokładnie tak, jak go widzisz (wielkie litery i cyfry, razem z myślnikami, jeśli są) albo dotknij **Skanuj kod QR** i zeskanuj kod z tego okna, i dotknij **Zapisz**. Klucz nie ma mylących znaków: nie ma w nim zera, litery O, jedynki ani litery I.
5. Dotknij **Testuj połączenie**. Komunikat „Połączenie z serwerem PC działa.” oznacza, że wszystko gotowe.

![Ustawienia aplikacji MusicSync z przyciskiem Znajdź komputer w sieci](docs/images/phone-settings-find-computer-pl.png)

Teraz w aplikacji Spotify wybierz playlistę, album lub utwór → **Udostępnij → MusicSync**. Utwory pobiorą się na komputerze i same trafią na telefon.

**Telefon nie znajduje komputera?** Sprawdź, czy oba urządzenia są w tej samej sieci Wi-Fi (nie w sieci dla gości), czy komputer jest włączony i czy w zasobniku jest ikona MusicSync Server. Pozostałe przyczyny i wpisywanie adresu ręcznie (także przez Tailscale poza domem): [`docs/SETUP_XIAOMI.md`](docs/SETUP_XIAOMI.pl.md#32-telefon-nie-znajduje-komputera). Na telefonach Xiaomi ustaw też Autostart i baterię **Bez ograniczeń** ([część 2](docs/SETUP_XIAOMI.pl.md#2-ustawienia-xiaomi-hyperos--miui--praca-w-tle)), żeby pobieranie nie przerywało się przy wygaszonym ekranie.

Dalsza część tego pliku jest dla zaawansowanych: ręczna instalacja z paczki ZIP, uruchomienie ze źródeł i opis konfiguracji.

## Jak to działa w skrócie

1. Na telefonie w aplikacji Spotify klikasz **Udostępnij → MusicSync** (albo wklejasz link playlisty, albumu lub utworu na zakładce **Dodaj playlistę**).
2. Telefon wysyła zlecenie HTTP (`POST /api/jobs`) na Twój serwer PC w sieci lokalnej LAN lub przez Tailscale.
3. Serwer PC pobiera i konwertuje utwory do MP3 (z tagami ID3), a telefon po zakończeniu ściąga gotowe pliki, sprawdza sumę SHA-256 i zapisuje je przez `MediaStore` w `Music/MusicSync/{folder}` (z automatyczną deduplikacją).
4. **Playlisty** Spotify są „żywe”: utwory leżą raz we wspólnej bibliotece `Music/MusicSync/All`, a każda playlista to plik `Music/MusicSync/<Nazwa>.m3u8`. Przycisk **Aktualizuj playlisty** pobiera tylko nowe utwory i przepisuje `.m3u8`; utwory usunięte z playlisty w Spotify znikają z `.m3u8`, ale zostają w `All`. Szczegóły: [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.pl.md#aktualizacja-playlist-biblioteka-all-i-pliki-m3u8), odtwarzacze czytające `.m3u8`: [`docs/SETUP_XIAOMI.pl.md`](docs/SETUP_XIAOMI.pl.md).
5. **Odtwarzacz** jest wbudowany: zakładka **Odtwarzacz** (ekran startowy) pokazuje playlisty, ostatnio odtwarzane i wyszukiwarkę, gra offline w tle z powiadomieniem i sterowaniem na ekranie blokady, pozwala wybrać wyjście dźwięku (głośnik, słuchawki, Bluetooth) i działa w samochodzie jako aplikacja **Android Auto** (po włączeniu „Nieznanych źródeł” w Android Auto). Zewnętrzny odtwarzacz nie jest potrzebny, choć pliki `.m3u8` nadal w nich działają. Szczegóły: [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.pl.md#odtwarzacz-media3-android-auto-wyjście-dźwięku), konfiguracja auta: [`docs/SETUP_XIAOMI.md`](docs/SETUP_XIAOMI.pl.md#44-android-auto).
6. **Narzędzia** (`yt-dlp`, `spotDL`) serwer PC aktualizuje sam raz na dobę (`Tools:AutoUpdate`), czekając na zakończenie trwających pobrań. Przycisk **Aktualizuj narzędzia** na telefonie dalej działa i nie dubluje przebiegu.

## Wymagania

### Serwer PC (`MusicSync.PcServer`)
- **System:** Windows (paczka wydaniowa `PcServer-win-x64.zip` jest self-contained i nie wymaga osobnego .NET Runtime) albo stale włączony komputer z Linuksem i Dockerem jako serwer domowy dla całej rodziny — zob. [`docs/HOME_SERVER.pl.md`](docs/HOME_SERVER.pl.md).
- **Budowanie ze źródeł:** .NET SDK zgodny z [`global.json`](global.json) (`10.0.401`).
- **Silnik 1 (`spotDl`, domyślny):**
  - [`spotdl`](https://github.com/spotDL/spotify-downloader), `yt-dlp` i `FFmpeg`. Na Windows serwer przy starcie sam pobiera brakujące narzędzia (`Tools:DownloadMissingOnStartup`, `spotdl.exe` bez Pythona) do folderu narzędzi: `tools/` obok programu albo `%LOCALAPPDATA%\MusicSync\tools`, gdy do folderu programu nie można pisać (instalacja w Program Files),
  - zamiast tego można użyć własnych: Python 3.10+ z `pip install spotdl` oraz `yt-dlp` i `FFmpeg` w `PATH` (lub `tools/yt-dlp.exe` i `tools/ffmpeg/bin/ffmpeg.exe`).
  - `GET /api/health` zgłasza `spotDlAvailable: true` tylko wtedy, gdy dostępne są wszystkie trzy narzędzia (`yt-dlp`, `ffmpeg`, `spotdl`).
  - Na Windows serwer sam uruchamia `yt-dlp -U` i `pip install -U spotdl` raz na dobę (sekcja `Tools:AutoUpdate`, domyślnie 24 h, pierwsza próba 5 min po starcie). Automatyczna aktualizacja czeka na zakończenie zadań pobierania; wynik widać w logu i `GET /api/tools/update/status`.
- **Silnik 2 (`spotifyDirect`, opcjonalny):**
  - lokalny klient oparty na `librespot` / Zotify (`SpotifyDirect:ExecutablePath`) i plik poświadczeń (`SpotifyDirect:CredentialsPath`).

### Aplikacja Android (`MusicSync.AndroidApp`)
- Telefon z **Androidem 10+** (API 29+, `SupportedOSPlatformVersion=29.0`).
- Zainstalowany plik `MusicSync.apk` (z GitHub Releases lub zbudowany z `net10.0-android`).
- Szczegółowa konfiguracja telefonu Xiaomi (HyperOS/MIUI), sieci/Tailscale i odtwarzacza pod Android Auto: [`docs/SETUP_XIAOMI.pl.md`](docs/SETUP_XIAOMI.pl.md).

## Dla zaawansowanych: paczka ZIP i uruchomienie ze źródeł

Zwykła instalacja to `MusicSync-Server-Setup.exe` z [Instalacji w 5 minut](#instalacja-w-5-minut). Poniższe warianty są dla osób, które wolą przenośny folder bez instalatora albo budują serwer z kodu. Wersja z instalatora trzyma konfigurację w `%APPDATA%\MusicSync\appsettings.Local.json`, a pobrane narzędzia w `%LOCALAPPDATA%\MusicSync\tools`; wersja przenośna trzyma narzędzia w `tools/` obok programu, jeśli ma prawo zapisu do tego folderu.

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

## Źródła muzyki i nota prawna

- **Źródła muzyki:** Silnik 1 (`spotDl`, domyślny) pobiera metadane ze Spotify i wyszukuje pasujący dźwięk na **YouTube** (`yt-dlp` + `FFmpeg`), bez bezpośredniego pobierania strumienia ze Spotify. Silnik 2 (`spotifyDirect`, opcjonalny, np. Zotify / `librespot`) pobiera bezpośrednio z własnego konta Spotify użytkownika, czego regulamin Spotify może zabraniać i co grozi ograniczeniem lub blokadą konta.
- **Przeznaczenie i brak powiązań:** MusicSync służy wyłącznie do użytku osobistego z muzyką, do której pobrania lub archiwizacji użytkownik ma prawo. MusicSync nie jest powiązany ze Spotify ani YouTube i nie jest przez nie wspierany ani zatwierdzony.
- **Odpowiedzialność użytkownika:** Użytkownicy ponoszą odpowiedzialność za swoje działania i ich ewentualne konsekwencje prawne. Ten projekt nie wspiera nieuprawnionego pobierania materiałów chronionych prawem autorskim i nie ponosi odpowiedzialności za działania użytkowników.

## Testy i wydania CI

Uruchomienie testów po stronie .NET (bez potrzeby budowania APK):

```powershell
dotnet test tests/MusicSync.Shared.Tests
dotnet test tests/MusicSync.PcServer.Tests
dotnet test tests/MusicSync.PcTray.Tests
dotnet test tests/MusicSync.AndroidApp.Tests
dotnet test tests/MusicSync.Repository.Tests
```

Automatyczne wydanie w GitHub Actions ([`.github/workflows/release.yml`](.github/workflows/release.yml)) uruchamia się dla tagów `v*` (np. `v1.0.0`): buduje instalator `MusicSync-Server-Setup.exe` (Inno Setup, [`installer/`](installer/README.pl.md)) i paczkę `PcServer-win-x64.zip` (pilnując braku `appsettings.Local.json` i kluczy) oraz podpisuje `MusicSync.apk` przy użyciu sekretów repozytorium. Do wydania dołącza `SHA256SUMS.txt`.

Aplikacja na telefonie sama sprawdza najnowsze wydanie (**Ustawienia → Aktualizacja aplikacji**, opcjonalnie przy starcie najwyżej raz dziennie), pobiera `MusicSync.apk`, weryfikuje sumę SHA-256 z `SHA256SUMS.txt` i otwiera systemowy instalator. Tagi z sufiksem (`v1.3.0-rc1`) i wydania oznaczone jako pre-release są pomijane. Dane aplikacji zostają, jeśli nowa wersja jest podpisana tym samym kluczem; przejście z wersji zbudowanej lokalnie (klucz debug) wymaga jednorazowego odinstalowania — szczegóły w [`docs/SETUP_XIAOMI.md`](docs/SETUP_XIAOMI.pl.md#11-aktualizacja-aplikacji-z-github-releases).

## Pozostałe dokumenty

- [`docs/ARCHITECTURE.pl.md`](docs/ARCHITECTURE.pl.md) — architektura rozwiązania, przepływ danych, kontrakt REST + przykłady JSON, aktualizacja playlist (biblioteka `All` + `.m3u8`), wbudowany odtwarzacz (Media3, drzewo Android Auto, historia, wyjście dźwięku), dopisywanie nowego `IDownloadProvider`.
- [`docs/SETUP_XIAOMI.pl.md`](docs/SETUP_XIAOMI.pl.md) — konfiguracja Xiaomi (Autostart, bateria **Bez ograniczeń**), sieć/Tailscale, bezpieczeństwo HTTP, playlisty `.m3u8` w odtwarzaczach (Poweramp, VLC, Musicolet), odtwarzanie w tle i Android Auto („Nieznane źródła”).
- [`docs/HOME_SERVER.pl.md`](docs/HOME_SERVER.pl.md) — serwer domowy w Dockerze: instalacja, hasło właściciela, parowanie kilku telefonów, aktualizacja, kopia `/data`, reset hasła.
- [`docs/TESTING_DEVICE.pl.md`](docs/TESTING_DEVICE.pl.md) — test na telefonie i w Android Auto: zapora Windows, Tailscale, checklisty (w tym aktualizacja playlist, wbudowany odtwarzacz i serwer domowy z dwoma telefonami) i tabele wyników.
- [`THIRD_PARTY_NOTICES.pl.md`](THIRD_PARTY_NOTICES.pl.md) i [`LICENSE`](LICENSE) — licencje bibliotek oraz narzędzi zewnętrznych.
- [`SECURITY.md`](SECURITY.md) — zgłaszanie podatności oraz model zagrożeń i bezpieczeństwa *(po angielsku)*.
- [`CONTRIBUTING.md`](CONTRIBUTING.md) — środowisko programistyczne, uruchamianie testów, konwencje językowe i pull requesty *(po angielsku)*.

## Licencja

Ten projekt jest udostępniany na licencji [MIT](LICENSE).
