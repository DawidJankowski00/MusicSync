# Architektura MusicSync

[English](ARCHITECTURE.md) | **Polski**

Dokument opisuje strukturę rozwiązania, przepływ danych między telefonem i serwerem PC, kontrakt REST API z przykładami JSON opartymi o DTO z `MusicSync.Shared`, aktualizację playlist (wspólna biblioteka `All` + pliki `.m3u8`), wbudowany odtwarzacz (Media3, Android Auto, wyjście dźwięku) oraz sposób dodania nowego silnika pobierania (`IDownloadProvider`).

## Struktura rozwiązania (`MusicSync.sln`)

- `src/MusicSync.Shared` (`net10.0`) — wspólne kontrakty HTTP/JSON (`CreateJobRequest`, `HealthResponse`, `JobStatusResponse`, `TrackFileDto`, `PlaylistSnapshotResponse`, `PlaylistTrackDto`, `DownloadEngine`, `JobStatus`, `MusicSyncJson`, `CamelCaseEnumConverter`).
- `src/MusicSync.PcServer` (`net10.0`) — serwer ASP.NET Core Minimal API na Windows: uwierzytelnianie `ApiKeyMiddleware`, endpointy REST (`Health`, `Jobs`, `Playlists`, `Tools`), kolejka `JobQueueService`, magazynowanie stanu `JobStateStore`, silniki pobierania (`SpotDlProvider`, `SpotifyDirectProvider`), odczyt składu playlisty (`PlaylistSnapshotService`, `PlaylistReader`, `PlaylistSnapshotParser`), obsługa narzędzi (`ToolBootstrapper`, `IToolUpdateRunner`, `ToolUpdateService`, `ToolAutoUpdateScheduler`).
- `src/MusicSync.AndroidApp` (`net10.0-android`) — aplikacja .NET MAUI (Android 10+): odbieranie linków z akcji **Udostępnij** (`MainActivity`), ekran główny i ustawień (`MainViewModel`, `SettingsViewModel`), klient HTTP z obsługą wznowienia `Range` i SHA-256 (`SyncApiClient`), orkiestrator synchronizacji albumów i utworów (`SyncOrchestrator`), zapis do biblioteki przez `MediaStore` (`MediaStoreSaver`), aktualizacja playlist (`PlaylistUpdateService`, `LibraryIndex`, `PlaylistDiff`, `M3uWriter`, `MediaStorePlaylistWriter`) także raz dziennie w tle (`PlaylistUpdateWorker` na WorkManager, `PlaylistAutoUpdateRunner`) i przeniesienie starych folderów playlist do `All` (`LibraryMigrationPlan`, `LegacyTrackMatcher`, `AndroidLibraryMigrationMediaStore`) oraz wbudowany odtwarzacz (`PlaybackService` na Media3, `AndroidPlaybackController`, `AutoLibraryCallback`, `AudioOutputController` — część [Odtwarzacz](#odtwarzacz-media3-android-auto-wyjście-dźwięku)).
- `src/MusicSync.PcTray` (`net10.0-windows`) — aplikacja w zasobniku Windows, która uruchamia serwer, startuje z Windows i pokazuje okno konfiguracji (klucz dostępu, adresy i kod QR dla telefonu).
- `tests/MusicSync.Shared.Tests`, `tests/MusicSync.PcServer.Tests`, `tests/MusicSync.PcTray.Tests`, `tests/MusicSync.AndroidApp.Tests`, `tests/MusicSync.Repository.Tests` — testy jednostkowe, kontraktowe, integracyjne i repozytorium.

## Przepływ danych (end-to-end)

Diagram pokazuje zwykłe zadanie: album albo pojedynczy utwór pobiera się do folderu `Music/MusicSync/{folder}`, a potem przechodzi do biblioteki `All`. Link do **playlisty** Spotify idzie inną drogą — przez odczyt składu i bibliotekę `All` (część [Aktualizacja playlist](#aktualizacja-playlist-biblioteka-all-i-pliki-m3u8)).

```mermaid
sequenceDiagram
    participant U as Spotify / Użytkownik
    participant App as MusicSync.AndroidApp
    participant Api as MusicSync.PcServer (REST + ApiKeyMiddleware)
    participant Q as JobQueueService (Channel<Guid>)
    participant P as IDownloadProvider (spotDl / spotifyDirect)
    participant MS as Android MediaStore (Music/MusicSync)

    U->>App: Udostępnij link lub kliknij "Pobierz na telefon"
    App->>Api: POST /api/jobs (X-Api-Key, CreateJobRequest)
    Api-->>App: 202 Accepted { "jobId": "..." }
    Api->>Q: Zapis w JobStateStore + kolejka Channel<Guid>
    Q->>P: DownloadAsync(url, workDir, format, progress)
    loop Odpytywanie postępu (SyncOrchestrator)
        App->>Api: GET /api/jobs/{id}
        Api-->>App: 200 OK (JobStatusResponse: queued/running/completed)
    end
    Note over P,Q: JobFileScanner wylicza SizeBytes + SHA-256 gotowych plików
    loop Dla każdego pliku na liście files
        App->>MS: ContainsAsync(folder, fileName, sizeBytes)
        alt Pliku nie ma jeszcze w bibliotece
            App->>Api: GET /api/jobs/{id}/files/{name} (opcjonalnie Range: bytes=N-)
            Api-->>App: 200 OK / 206 Partial Content
            App->>App: Weryfikacja SHA-256 (VerifySha256OrThrow)
            App->>MS: Zapis audio/mpeg do Music/MusicSync/{folder}
        end
    end
    App->>Api: DELETE /api/jobs/{id} (sprzątanie po zapisie na telefon)
    Api-->>App: 204 No Content
    App->>MS: Przeniesienie plików z {folder} do All, zapis {nazwa}.m3u8 (ImportJobFolderAsync)
```

### Uwierzytelnianie i kontrakt JSON

- **Autoryzacja (`ApiKeyMiddleware`):** każde żądanie HTTP **poza** `GET /api/health` musi zawierać nagłówek `X-Api-Key` zgodny z `Server:ApiKey`. Porównanie odbywa się stałoczasowo (`CryptographicOperations.FixedTimeEquals`); brak lub niezgodność klucza zwraca `401 Unauthorized`.
- **Serializacja JSON (`MusicSyncJson.Options`):**
  - nazwy właściwości w `camelCase` (`PropertyNamingPolicy = JsonNamingPolicy.CamelCase`),
  - enumy serializowane jako tekst w `camelCase` (`DownloadEngine`: `"spotDl"`, `"spotifyDirect"`; `JobStatus`: `"queued"`, `"running"`, `"completed"`, `"partiallyCompleted"`, `"failed"`; `ToolUpdateState`: `"idle"`, `"running"`, `"completed"`),
  - rygorystyczna walidacja wymaganych parametrów konstruktorów rekordów i adnotacji nullability (`RespectRequiredConstructorParameters = true`, `RespectNullableAnnotations = true`).

## Endpointy REST API

### `GET /api/health`

Publiczny endpoint (nie wymaga `X-Api-Key`). Zwraca wersję serwera i informację, które silniki pobierania są gotowe do pracy na PC.

**Odpowiedź `200 OK` (`HealthResponse`):**

<!-- dto:HealthResponse -->
```json
{
  "serverVersion": "1.0.0",
  "spotDlAvailable": true,
  "spotifyDirectAvailable": false
}
```

### `POST /api/jobs`

Wymaga `X-Api-Key`. Waliduje adres `http://` lub `https://`, poprawność enuma `engine` oraz format audio (`mp3`, `m4a`, `flac`, `opus`, `ogg`, `wav`, `aac`), po czym wstawia zadanie do kolejki `JobQueueService`.

**Żądanie (`CreateJobRequest`):**

<!-- dto:CreateJobRequest -->
```json
{
  "url": "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC",
  "engine": "spotDl",
  "audioFormat": "mp3",
  "folderName": "Road Trip"
}
```

(`folderName` jest opcjonalne i używa go tylko telefon. Bez niego telefon daje każdemu albumowi lub utworowi własny folder, `spotify-album-{id}` albo `spotify-track-{id}`; zobacz „Albumy i pojedyncze utwory” w części [Aktualizacja playlist](#aktualizacja-playlist-biblioteka-all-i-pliki-m3u8).)

**Pobranie wybranych utworów playlisty (`trackIds`):** przy aktualizacji playlisty telefon nie zleca całej playlisty, tylko utwory, których brakuje w bibliotece. Podaje wtedy listę Spotify track ID wyznaczoną ze snapshotu (`GET /api/playlists/snapshot`); `url` pozostaje linkiem playlisty (kontekst zadania), a serwer pobiera wyłącznie wskazane utwory, nie sprawdzając, czy nadal należą do playlisty:

```json
{
  "url": "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC",
  "engine": "spotDl",
  "audioFormat": "mp3",
  "trackIds": ["748InvlEYQiWTVFQN1okdX", "4uLU6hMCjMI75M1A2tKUQC"]
}
```

- `trackIds` pominięte albo `null` — pobierana jest cała zawartość `url` (jak dotąd),
- pusta lista, więcej niż 200 identyfikatorów (`JobsEndpoints.MaxTrackIds`) albo identyfikator inny niż 22 znaki base62 — `400 Bad Request` z błędem w polu `trackIds`,
- duplikaty są usuwane; telefon dzieli dłuższe listy na kilka zadań.

**Odpowiedź `202 Accepted` (`Location: /api/jobs/{jobId}`):**

```json
{
  "jobId": "4f8a2b1c-9d3e-4a7b-8c1d-2e3f4a5b6c7d"
}
```

Kody błędów: `400 Bad Request` (`ValidationProblem`), `401 Unauthorized`.

### `GET /api/jobs/{id}`

Wymaga `X-Api-Key`. Zwraca aktualny stan zadania. Lista `files` pozostaje pusta do czasu zakończenia pracy silnika (gdy `JobFileScanner` wyliczy rozmiary i sumy SHA-256).

**Odpowiedź `200 OK` (`JobStatusResponse`):**

<!-- dto:JobStatusResponse -->
```json
{
  "jobId": "4f8a2b1c-9d3e-4a7b-8c1d-2e3f4a5b6c7d",
  "status": "completed",
  "totalFiles": 2,
  "readyFiles": 2,
  "lastMessage": "Pobrano 2 z 2 utworów.",
  "files": [
    {
      "fileName": "Axemo - Touch Me.mp3",
      "sizeBytes": 3145728,
      "sha256": "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"
    },
    {
      "fileName": "PUMPSOUND - ROSES.mp3",
      "sizeBytes": 4194304,
      "sha256": "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08"
    }
  ]
}
```

Struktura pojedynczego elementu z tablicy `files`:

<!-- dto:TrackFileDto -->
```json
{
  "fileName": "Axemo - Touch Me.mp3",
  "sizeBytes": 3145728,
  "sha256": "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
  "trackId": "748InvlEYQiWTVFQN1okdX"
}
```

`trackId` (opcjonalne) to Spotify track ID pliku. spotDL pobiera każdy plik z ID utworu w nazwie (`SpotDlFileNames`). `JobFileScanner` odczytuje to ID i usuwa je z nazwy, chyba że dwa utwory mają tego samego wykonawcę i tytuł (`Wykonawca - Tytuł [id].mp3`). Plik bez ID (własny `SpotDl:OutputTemplate`) jest dopasowywany po nazwie do pliku `*.spotdl`; gdy dopasowanie nie jest jednoznaczne (albo serwer jest starszy), pola nie ma. Telefon używa go jako klucza w indeksie biblioteki: w zadaniu aktualizacji playlisty plik bez `trackId` (albo z ID spoza zleconych `trackIds`) nie jest przesyłany na telefon i liczy się jako niepobrany — telefon zleci go ponownie przy następnej aktualizacji.

Kody błędów: `401 Unauthorized`, `404 Not Found`.

### `GET /api/jobs/{id}/files/{name}`

Wymaga `X-Api-Key`. Strumieniuje gotowy plik audio z katalogu roboczego zadania. Ścieżka jest sprawdzana przez `JobsPathGuard` (ochrona przed path traversal). Włączona obsługa `enableRangeProcessing: true`: obsługuje nagłówek `Range: bytes=N-` i zwraca `206 Partial Content` (albo `416 Requested Range Not Satisfiable` gdy offset odpowiada końcowi pliku).

Nagłówki odpowiedzi: odpowiedni typ MIME audio (`audio/mpeg` dla `.mp3`), `Accept-Ranges: bytes`, `Content-Length`.

Kody błędów: `400 Bad Request` (niebezpieczna nazwa/ścieżka), `401 Unauthorized`, `404 Not Found`, `416 Requested Range Not Satisfiable`.

### `DELETE /api/jobs/{id}`

Wymaga `X-Api-Key`. Anuluje trwające zadanie lub usuwa zakończone zadanie wraz z jego plikami tymczasowymi na PC (`JobQueueService.DeleteJob`).

Kody odpowiedzi:
- `204 No Content` — zadanie zostało usunięte (lub zlecono jego anulowanie),
- `404 Not Found` — zadanie o podanym ID nie istnieje,
- `409 Conflict` — plik z katalogu zadania jest chwilowo zablokowany przez system operacyjny,
- `401 Unauthorized`.

### Limity czasu zadania (`JobLimits`)

Zadania wykonują się jedno po drugim, więc zawieszone pobieranie zablokowałoby wszystkie następne. `JobQueueService` zatrzymuje trwające zadanie, gdy:

- przez `NoProgressMinutes` (domyślnie 30) silnik nie wypisał żadnej linii i nie zmienił się żaden plik w folderze zadania,
- albo całe zadanie trwa dłużej niż `MaxHours` (domyślnie 24); czas czekania w kolejce się nie liczy.

Drzewo procesów silnika jest kończone, plik w trakcie zapisu usuwany, a gotowe pliki zostają dostępne: zadanie kończy się jako `partiallyCompleted` (albo `failed`, gdy nie ma plików) z komunikatem w języku telefonu, a następne zadanie rusza. Czas uśpienia komputera się nie liczy.

```json
{
  "JobLimits": {
    "NoProgressMinutes": 30,
    "MaxHours": 24
  }
}
```

To wartości domyślne; zmienisz je w `appsettings.Local.json` albo w zmiennych środowiskowych (`JobLimits__NoProgressMinutes`). `0` wyłącza limit; liczba ujemna zatrzymuje serwer przy starcie.

### `POST /api/tools/update`

Wymaga `X-Api-Key`. Zleca (lub zwraca bieżący stan) asynchronicznej aktualizacji narzędzi CLI (`yt-dlp -U` i `pip install -U spotdl`) realizowanej w tle przez `ToolUpdateService` (niezależnie od czasu trwania żądania HTTP).

Aktualizacja nigdy nie działa obok pobierania ani odczytu playlisty (`ToolUseGate`): zlecona w ich trakcie czeka na ich koniec i rusza przed następnym zadaniem, zadanie utworzone w trakcie aktualizacji zostaje w stanie `queued`, aż się skończy, a odczyt playlisty (`GET /api/playlists/snapshot`) odpowiada do tego czasu `202`. Pobieranie i odczyt playlisty mogą działać obok siebie. Aktualizacja jest zatrzymywana po 10 minutach, więc zawieszona nie blokuje reszty. Gdy aktualizacja czeka, `state` to `running`, a `waitingForDownload` to `true` (w innych przypadkach pola nie ma albo jest `null`).

Na Linuksie, gdzie narzędzia należą do obrazu kontenera albo systemu, nic nie jest uruchamiane: odpowiedź to `200 OK` ze `state` `completed`, `succeeded` `false`, `managedOutside` `true` i `errorMessage` z informacją, jak je zaktualizować. Ustawienie `Tools:AutoUpdate:Enabled` na `true` pozwala serwerowi aktualizować je samemu.

**Odpowiedź `202 Accepted` (`Location: /api/tools/update/status`, model `ToolUpdateStatus`):**

```json
{
  "state": "running",
  "succeeded": null,
  "ytDlp": null,
  "spotDl": null,
  "errorMessage": null,
  "startedAtUtc": "2026-12-02T11:00:00Z",
  "completedAtUtc": null,
  "automatic": false,
  "nextAutomaticRunAtUtc": "2026-12-02T11:05:00Z"
}
```

### `GET /api/tools/update/status`

Wymaga `X-Api-Key`. Zwraca aktualny lub ostatni wynik aktualizacji narzędzi (`ToolUpdateStatus` + wyniki `ToolCommandResult` dla `ytDlp` i `spotDl`).

**Odpowiedź `200 OK`:**

```json
{
  "state": "completed",
  "succeeded": true,
  "ytDlp": {
    "toolName": "yt-dlp",
    "succeeded": true,
    "exitCode": 0,
    "output": "yt-dlp is up to date",
    "errorMessage": null
  },
  "spotDl": {
    "toolName": "spotdl",
    "succeeded": true,
    "exitCode": 0,
    "output": "Requirement already satisfied: spotdl",
    "errorMessage": null
  },
  "errorMessage": null,
  "startedAtUtc": "2026-12-02T11:00:00Z",
  "completedAtUtc": "2026-12-02T11:00:18Z",
  "automatic": true,
  "nextAutomaticRunAtUtc": "2026-12-03T11:00:00Z"
}
```

`automatic` mówi, czy bieżący lub ostatni przebieg zlecił harmonogram (`true`) czy żądanie HTTP (`false`); `nextAutomaticRunAtUtc` to data następnej automatycznej próby albo `null`, gdy harmonogram jest wyłączony.

### Automatyczna aktualizacja narzędzi (`Tools:AutoUpdate`)

Serwer sam uruchamia tę samą aktualizację (`yt-dlp -U` i `pip install -U spotdl`) według harmonogramu realizowanego przez `ToolAutoUpdateScheduler`:

- pierwsza próba wypada `StartupDelayMinutes` po starcie serwera (domyślnie 5 minut), kolejne co `IntervalMinutes` (domyślnie 1440 = 24 h),
- gdy `JobQueueService` ma zadanie w kolejce albo w toku, przebieg czeka na zakończenie kolejki (sprawdza stan co 30 s) i dopiero wtedy startuje,
- aktualizację wykonuje ten sam `ToolUpdateService`, więc ręczne `POST /api/tools/update` w trakcie przebiegu automatycznego (i odwrotnie) nie uruchamia drugiego przebiegu,
- wynik każdego przebiegu trafia do logu serwera (`Aktualizacja narzędzi (automatyczna) zakończona sukcesem/błędem`) oraz do `GET /api/tools/update/status`,
- błąd narzędzia albo nieoczekiwany wyjątek jest zapisywany i nie zatrzymuje serwera ani kolejnych przebiegów.

Konfiguracja w `appsettings.json` (można nadpisać w `appsettings.Local.json`):

```json
{
  "Tools": {
    "AutoUpdate": {
      "IntervalMinutes": 1440,
      "StartupDelayMinutes": 5
    }
  }
}
```

`IntervalMinutes` musi być liczbą dodatnią, a `StartupDelayMinutes` nieujemną; złe wartości zatrzymują start serwera (`OptionsValidationException`). `Enabled` nie jest tam ustawione: harmonogram jest domyślnie włączony na Windows i wyłączony na Linuksie, gdzie narzędzia pochodzą z systemu albo obrazu kontenera. `Tools:AutoUpdate:Enabled` w `appsettings.Local.json` albo w środowisku (`Tools__AutoUpdate__Enabled`) to zmienia; `false` wyłącza tylko harmonogram — ręczne `POST /api/tools/update` dalej działa na Windows.

### `GET /api/playlists/snapshot`

Wymaga `X-Api-Key`, parametr `url` = link playlisty Spotify. Zwraca aktualny skład playlisty (Spotify track ID w kolejności playlisty) — podstawa aktualizacji playlist na telefonie. Serwer uruchamia w tle `spotdl save <url> --save-file … --lyrics` (puste `--lyrics` wyłącza szukanie tekstów) i czyta zapisany plik `.spotdl` (`PlaylistReader`, `PlaylistSnapshotParser`). Odczyt trwa od kilkudziesięciu sekund do kilku minut (Spotify dławi zapytania), dlatego odpowiedź jest asynchroniczna (`PlaylistSnapshotService`): naraz czytana jest jedna playlista, wynik jest pamiętany 10 min, błąd 60 s (`PlaylistSnapshot:*` w konfiguracji), limit jednego odczytu to 15 min.

Link jest sprowadzany do postaci `https://open.spotify.com/playlist/{id}` (parametry `?si=…` i prefiks `intl-xx` są pomijane).

Kody odpowiedzi:
- `202 Accepted` + `Retry-After: 5` — odczyt trwa; zapytaj ponownie tym samym adresem: `{ "state": "running", "message": "…" }`,
- `200 OK` — model `PlaylistSnapshotResponse`:

```json
{
  "url": "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC",
  "name": "Moja playlista nr 1",
  "tracks": [
    { "trackId": "748InvlEYQiWTVFQN1okdX", "title": "Tytuł", "artists": ["Wykonawca"], "album": "Album", "durationSeconds": 98 }
  ]
}
```

- `400 Bad Request` — `url` nie jest linkiem do playlisty Spotify: `{ "error": "…" }`,
- `502 Bad Gateway` — spotDL nie odczytał playlisty; `error` mówi dlaczego (np. playlista prywatna albo generowana dla konta, jak Daily Mix); tak samo zgłaszana jest pusta lista utworów, więc telefon zachowuje zapisaną playlistę,
- `401 Unauthorized`.

## Aktualizacja playlist (biblioteka `All` i pliki `.m3u8`)

Playlisty Spotify nie są już kopiowane do osobnych folderów. Każdy utwór leży na telefonie **raz**, we wspólnej bibliotece, a playlista to plik `.m3u8` ze ścieżkami do tych plików:

```text
Music/MusicSync/
├── All/                                   ← każdy utwór jeden raz (MediaStore, RELATIVE_PATH = Music/MusicSync/All/)
│   ├── Axemo - Touch Me.mp3
│   └── PUMPSOUND - ROSES.mp3
├── Road Trip.m3u8                         ← playlista: #EXTM3U, #EXTINF + ścieżki względne „All/<plik>”
└── Chill.m3u8
```

- **Indeks biblioteki** (`LibraryIndex`, plik `library-index.json` w prywatnym katalogu aplikacji) trzyma utwory (`trackId` → nazwa pliku w `All`, tytuł, wykonawcy, album, długość, rozmiar, SHA-256) i zsynchronizowane playlisty (link, nazwa, `trackIds` w kolejności Spotify, nazwa pliku `.m3u8`, liczba dodanych/usuniętych przy ostatniej aktualizacji). Kluczem jest Spotify track ID, więc utwór obecny w dwóch playlistach pobiera się raz, a obie listy `.m3u8` wskazują ten sam plik.
- **Plik `.m3u8`** (`M3uWriter`) to UTF-8 bez BOM, ścieżki względne `All/<plik>` (z separatorem `/`), więc odtwarzacz znajduje pliki niezależnie od tego, gdzie zamontowana jest pamięć. Nazwa pochodzi od nazwy playlisty w Spotify (znaki niedozwolone są zastępowane); dwie różne playlisty o tej samej nazwie dostają sufiks z 6 pierwszych znaków ID playlisty, np. `Chill (37i9dQ).m3u8`. Zapis i usuwanie idą przez `MediaStore` (`MediaStorePlaylistWriter`), bez uprawnień do całej pamięci.
- **Różnica** (`PlaylistDiff`) porównuje zapisaną playlistę i indeks z aktualnym snapshotem: utwory do pobrania (nie ma ich w `All`), utwory użyte z biblioteki bez pobierania (są już z innej playlisty), dodane, usunięte i zmiana kolejności. Plik `.m3u8` jest przepisywany tylko przy zmianie składu, kolejności lub nazwy albo po pobraniu brakujących plików — bez zmian odtwarzacze nie muszą go ponownie skanować.
- **Utwory usunięte z playlisty w Spotify** znikają z jej `.m3u8`, ale plik zostaje w `All`: aktualizacja nigdy nie usuwa utworów. Tylko usunięcie playlisty na telefonie może usunąć jej utwory, gdy użytkownik to wybierze (`PlaylistDeletion`). Utwory, których nie ma już na żadnej playliście, ekran główny pokazuje jako „Utwory spoza playlist: N (zostają w Music/MusicSync/All)”.
- **Zmiana nazwy playlisty w Spotify** — powstaje plik `.m3u8` pod nową nazwą, stary jest usuwany.
- **Przeniesienie starych folderów** (`LibraryMigrationPlan`, `AndroidLibraryMigrationMediaStore`): przy pierwszym uruchomieniu nowej wersji pliki z `Music/MusicSync/<playlista>/` są przenoszone do `All` przez zmianę `RELATIVE_PATH` (bez kopiowania bajtów) i dostają tymczasowe ID `legacy:…`; folder staje się wpisem `legacy-folder:…` z własnym `.m3u8`. Przy pierwszej aktualizacji tej playlisty z linku Spotify `LegacyTrackMatcher` podmienia tymczasowe ID na Spotify ID (jednoznaczne dopasowanie po wykonawcy i tytule), a wpis starego folderu jest zastępowany playlistą Spotify — bez ponownego pobierania tych utworów.
- **Uruchomienie:** udostępnienie linku playlisty do MusicSync dopisuje ją do indeksu i od razu pobiera (`AddPlaylistAsync`); przycisk **Aktualizuj playlisty** na zakładce **Dodaj playlistę** aktualizuje po kolei wszystkie playlisty z indeksu (`UpdateAllAsync`). Błąd jednej playlisty (np. PC nie odczytał składu) nie zatrzymuje pozostałych. Albumy i pojedyncze utwory idą zwykłym zadaniem (diagram wyżej) i nie są aktualizowane.
- **Albumy i pojedyncze utwory** (`ImportJobFolderAsync`): gdy zadanie zapisze pliki, także po anulowaniu albo błędzie, `SyncOrchestrator.FilesSaved` uruchamia takie samo przeniesienie jak dla starych folderów, w tej samej kolejce co aktualizacje playlist. Jeśli aplikacja zostanie wcześniej zamknięta, zrobi to przy następnym uruchomieniu. Folder nazwany przez użytkownika staje się wpisem o tej nazwie. Folder `spotify-album-{id}` albo `spotify-track-{id}` (`LibraryMigrationPlan.BuildJobFolder`) staje się wpisem z linkiem Spotify, nazwanym od tagu albumu albo „Wykonawca - Tytuł”; ten sam link pobrany ponownie trafia do tego wpisu i nie dodaje drugich kopii. Takie wpisy (`IsFromJob`, `IsAlbumOrTrackUrl`) nigdy nie są odczytywane z PC, a udostępniona playlista ich nie zastępuje.
- **Automatyczna aktualizacja w tle** (`PlaylistAutoUpdateRunner`, `PlaylistUpdateWorker`, `WorkManagerPlaylistScheduler`): domyślnie włączona; okresowe zadanie WorkManager `musicsync-playlist-auto-update` raz na dobę, z jedynym warunkiem „jest jakakolwiek sieć” (bez wymogu Wi-Fi ani ładowania). `MainApplication.OnCreate` przy każdym starcie aplikacji planuje je (`ExistingPeriodicWorkPolicy.Update`, bez dublowania) albo odwołuje, zależnie od włącznika. Przebieg:
  1. włącznik wyłączony → koniec; brak adresu PC lub klucza w Ustawieniach → koniec bez błędu;
  2. `GET /api/health` z limitem 20 s — PC wyłączony albo telefon poza siecią domową → wynik `Retry` bez komunikatu dla użytkownika; WorkManager ponawia z rosnącym liniowo odstępem (pierwszy raz po 30 min), a następny dzienny przebieg i tak przyjdzie;
  3. `UpdateAllAsync` (ten sam kod co przycisk), zapis daty i podsumowania w `Preferences` (`musicsync.playlists.auto_update_last_utc`, `…_last_summary`);
  4. powiadomienie (kanał „Zmiany w playlistach”) **tylko** gdy któraś playlista się zmieniła: tytuł „MusicSync — playlisty zaktualizowane”, treść np. `Road Trip: +3, −1 · Chill: +1, −0`; playlisty z błędem są pomijane w treści (ich stan widać na zakładce **Dodaj playlistę**).
  
  Ekran **Ustawienia** ma sekcję **Playlisty**: włącznik „Aktualizuj playlisty automatycznie raz dziennie” (zapis w `Preferences` i zaplanowanie/odwołanie zadania od razu) i datę ostatniej automatycznej aktualizacji z podsumowaniem. HyperOS/MIUI może opóźniać zadania w tle bez Autostartu i baterii „Bez ograniczeń” ([SETUP_XIAOMI](SETUP_XIAOMI.pl.md), część 2).

```mermaid
sequenceDiagram
    participant U as Użytkownik
    participant App as PlaylistUpdateService (telefon)
    participant Idx as library-index.json
    participant Api as MusicSync.PcServer
    participant MS as MediaStore (Music/MusicSync)

    U->>App: Udostępnij link playlisty / „Aktualizuj playlisty”
    App->>Idx: LoadAsync (utwory w All + playlisty)
    loop Dla każdej playlisty z indeksu
        loop Aż odczyt skończony
            App->>Api: GET /api/playlists/snapshot?url=…
            Api-->>App: 202 Accepted (running, Retry-After) albo 200 OK (PlaylistSnapshotResponse)
        end
        App->>App: LegacyTrackMatcher.ReconcileWithSnapshot + PlaylistDiff.Compute
        opt Są utwory, których nie ma w All (paczki po ≤ 200)
            App->>Api: POST /api/jobs { url, trackIds: [brakujące] }
            loop Odpytywanie
                App->>Api: GET /api/jobs/{id}
            end
            loop Pliki z trackId z listy
                App->>Api: GET /api/jobs/{id}/files/{name}
                App->>MS: Zapis do Music/MusicSync/All
                App->>Idx: UpsertTrack (trackId → plik)
            end
            App->>Api: DELETE /api/jobs/{id}
        end
        opt Skład, kolejność lub nazwa się zmieniły albo coś pobrano
            App->>MS: Zapis {Playlista}.m3u8 (ścieżki All/…), usunięcie starego pliku po zmianie nazwy
        end
        App->>Idx: UpsertPlaylist (trackIds w kolejności, +dodane, −usunięte) + SaveAsync
    end
    App-->>U: „Zaktualizowano N/M playlist: …” (usunięte utwory zostają w All)
```

## Odtwarzacz (Media3, Android Auto, wyjście dźwięku)

Aplikacja ma własny odtwarzacz offline; zewnętrzny odtwarzacz nie jest już potrzebny (pliki `.m3u8` nadal działają w Poweramp, VLC czy Musicolet). Zakładka **Odtwarzacz** jest ekranem startowym; obok są **Dodaj playlistę** (dawny ekran główny z linkami Spotify) i **Ustawienia**.

**Biblioteka do odtwarzania.** `PlayerLibrary` składa playlisty i utwory z indeksu `library-index.json` (ten sam, który prowadzi aktualizacja playlist) i z `MediaStore` (`MediaStoreTrackFileResolver` szuka pliku utworu w `Music/MusicSync/All`). Utwór bez pliku na telefonie nie jest pokazywany. Biblioteka czytana jest na żądanie (`IPlayerLibraryProvider`), więc ekran widzi wynik **Aktualizuj playlisty** bez restartu. Pliki z poprzedniej instalacji aplikacji należą w `MediaStore` do innego właściciela — żeby je widzieć, aplikacja prosi o `READ_MEDIA_AUDIO` (Android 13+; `READ_EXTERNAL_STORAGE` do Androida 12), a bez zgody pokazuje baner z przyciskiem (`MediaPermissionPrompt`).

**Ekrany.** `PlayerHomeViewModel` (kafelki playlist, „Ostatnio odtwarzane”, lista playlist), `SearchViewModel` (`LibrarySearch`: tytuł, wykonawca, playlista, bez polskich znaków i wielkości liter), `PlaylistDetailViewModel` (lista utworów, odtwarzanie od wybranego, losowo), pasek bieżącego utworu `MiniPlayerViewModel` nad zakładkami, pełny ekran `NowPlayingViewModel` (okładka, przewijanie, losowo / powtarzanie) i kolejka `QueueViewModel` (następne utwory w kolejności grania, skok do wybranego).

**Silnik.** `PlaybackService` to `MediaLibraryService` z Media3 i jednym współdzielonym `ExoPlayer`. Media3 sama pokazuje powiadomienie multimedialne i sterowanie na ekranie blokady, trzyma usługę na pierwszym planie (`foregroundServiceType="mediaPlayback"`) na czas grania i obsługuje przyciski słuchawek. ExoPlayer ma fokus audio (pauza przy rozmowie, ściszenie przy nawigacji) i pauzę po odłączeniu słuchawek (`SetHandleAudioBecomingNoisy`). `AndroidPlaybackController` (`IPlaybackController`) jest jedynym miejscem, które steruje odtwarzaczem — ekrany telefonu i Android Auto korzystają z tej samej kolejki (`PlaybackQueue`: kolejność, losowo, powtarzanie).

**Stan na dysku** (katalog danych aplikacji, poza `Music/`):

| Plik | Zawartość | Po co |
|------|-----------|-------|
| `library-index.json` | playlisty, utwory (Spotify ID), nazwy plików w `All` | biblioteka i aktualizacja playlist |
| `playback-queue.json` | kolejka, bieżący utwór, pozycja, losowo / powtarzanie | wznowienie po ponownym uruchomieniu (`PlaybackRestoreInitializer`) |
| `playback-history.json` | do 20 ostatnio odtwarzanych playlist i utworów (`PlaybackHistory`) | „Ostatnio odtwarzane” na telefonie i w Android Auto |

**Android Auto.** Usługa ma filtry `androidx.media3.session.MediaLibraryService` i `android.media.browse.MediaBrowserService`, a manifest wpis `com.google.android.gms.car.application` — dzięki temu MusicSync pojawia się w aucie jako aplikacja multimedialna. `AutoLibraryCallback` zamienia węzły `BrowseTree` (bez zależności od Androida, testowane jednostkowo) na elementy Media3:

```
root
├── recent        „Ostatnio odtwarzane” (z playback-history.json)
├── playlists     „Playlisty” → playlist|<id> → track|<id>
└── playlist|all-tracks  „Wszystkie utwory” → track|<id>
```

Identyfikatory węzłów są stabilne, więc auto może je zapamiętać. Wybór utworu w playliście gra całą playlistę od tego utworu, przez ten sam kontroler co na telefonie (ta sama historia i wznowienie). Wyszukiwanie głosowe i z klawiatury w aucie (`OnSearch` / `OnGetSearchResult`) używa `LibrarySearch`. Aplikacja zainstalowana spoza Sklepu Play pojawia się w Android Auto dopiero po włączeniu **Nieznanych źródeł** w ustawieniach programisty Android Auto ([SETUP_XIAOMI](SETUP_XIAOMI.pl.md#44-android-auto)).

**Wyjście dźwięku.** `AudioOutputController` (bez zależności od Androida) trzyma listę wyjść i bieżące wyjście; `AndroidAudioOutputPlatform` czyta je z `AudioManager.GetDevices` (głośnik, przewodowe, Bluetooth A2DP / LE, USB), słucha podłączeń (`AudioDeviceCallback`) i zmian trasy (`MediaRouter`). Przycisk na pasku bieżącego utworu i na pełnym ekranie otwiera systemowe okno wyboru wyjścia (`SystemOutputSwitcherDialogController`); gdy system go nie pokaże, aplikacja otwiera własny arkusz (`AudioOutputSheet`) i kieruje dźwięk przez `ExoPlayer.setPreferredAudioDevice`. Ikona ma kolor akcentu, gdy dźwięk nie idzie przez głośnik; odłączenie wybranego urządzenia przywraca wyjście domyślne.

## Jak dopisać nowy `IDownloadProvider`

Kolejka `JobQueueService` korzysta z wzorca Strategy opartego o Keyed DI (`IDownloadProvider` rejestrowany dla wartości enuma `DownloadEngine`). Aby dodać nowy silnik:

1. **Rozszerz enum `DownloadEngine`** w `src/MusicSync.Shared/DownloadEngine.cs` (atrybut `[JsonConverter(typeof(CamelCaseEnumConverter<DownloadEngine>))]` automatycznie zmapuje go w JSON na `camelCase`).
2. **Zaimplementuj `IDownloadProvider`** w `src/MusicSync.PcServer/Providers/` (wzoruj się na `SpotDlProvider` lub `SpotifyDirectProvider`):
   - ustaw właściwość `Engine` na nową wartość `DownloadEngine`,
   - w `DownloadAsync(url, outputDirectory, audioFormat, progress, cancellationToken)` zapisuj gotowe pliki do `outputDirectory`, raportuj postęp przez `progress?.Report(new DownloadProgress(total, ready, message))`, respektuj `cancellationToken` i zwróć `DownloadResult(DownloadOutcome, totalFiles, lastMessage)`.
   - nie musisz ręcznie liczyć SHA-256 plików — po powrocie z `DownloadAsync` wykonuje to automatycznie `JobFileScanner.ScanAsync(workingDirectory)`.
3. **Zarejestruj providera w DI** w `src/MusicSync.PcServer/Program.cs`, używając `builder.Services.AddDownloadProvider<MojProvider>(DownloadEngine.MojSilnik)` (z `JobServiceCollectionExtensions`) albo `AddKeyedSingleton<IDownloadProvider>(DownloadEngine.MojSilnik, ...)`.
4. **Dodaj wykrywanie gotowości w `/api/health` i testy:**
   - rozbuduj `IEngineAvailabilityProbe` (`ToolEngineAvailabilityProbe`) oraz `HealthResponse`, jeśli klient mobilny ma widzieć dostępność nowego silnika,
   - dodaj testy jednostkowe i integracyjne w `tests/MusicSync.PcServer.Tests/`.
