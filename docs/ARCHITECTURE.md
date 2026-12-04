# Architektura MusicSync

Dokument opisuje strukturę rozwiązania, przepływ danych między telefonem i serwerem PC, kontrakt REST API z przykładami JSON opartymi o DTO z `MusicSync.Shared` oraz sposób dodania nowego silnika pobierania (`IDownloadProvider`).

## Struktura rozwiązania (`MusicSync.sln`)

- `src/MusicSync.Shared` (`net10.0`) — wspólne kontrakty HTTP/JSON (`CreateJobRequest`, `HealthResponse`, `JobStatusResponse`, `TrackFileDto`, `DownloadEngine`, `JobStatus`, `MusicSyncJson`, `CamelCaseEnumConverter`).
- `src/MusicSync.PcServer` (`net10.0`) — serwer ASP.NET Core Minimal API na Windows: uwierzytelnianie `ApiKeyMiddleware`, endpointy REST (`Health`, `Jobs`, `Tools`), kolejka `JobQueueService`, magazynowanie stanu `JobStateStore`, silniki pobierania (`SpotDlProvider`, `SpotifyDirectProvider`), obsługa narzędzi (`ToolBootstrapper`, `ToolUpdateService`).
- `src/MusicSync.AndroidApp` (`net10.0-android`) — aplikacja .NET MAUI (Android 10+): odbieranie linków z akcji **Udostępnij** (`MainActivity`), ekran główny i ustawień (`MainViewModel`, `SettingsViewModel`), klient HTTP z obsługą wznowienia `Range` i SHA-256 (`SyncApiClient`), orkiestrator synchronizacji (`SyncOrchestrator`), zapis do biblioteki przez `MediaStore` (`MediaStoreSaver`).
- `tests/MusicSync.Shared.Tests`, `tests/MusicSync.PcServer.Tests`, `tests/MusicSync.AndroidApp.Tests`, `tests/MusicSync.Repository.Tests` — testy jednostkowe, kontraktowe, integracyjne i repozytorium.

## Przepływ danych (end-to-end)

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

(`folderName` jest opcjonalne; wartość `null` oznacza domyślny folder po stronie klienta `FallbackFolderName` = `"Playlista"`.)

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
  "sha256": "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"
}
```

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

### `POST /api/tools/update`

Wymaga `X-Api-Key`. Zleca (lub zwraca bieżący stan) asynchronicznej aktualizacji narzędzi CLI (`yt-dlp -U` i `pip install -U spotdl`) realizowanej w tle przez `ToolUpdateService` (niezależnie od czasu trwania żądania HTTP).

**Odpowiedź `202 Accepted` (`Location: /api/tools/update/status`, model `ToolUpdateStatus`):**

```json
{
  "state": "running",
  "succeeded": null,
  "ytDlp": null,
  "spotDl": null,
  "errorMessage": null,
  "startedAtUtc": "2026-12-02T11:00:00Z",
  "completedAtUtc": null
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
  "completedAtUtc": "2026-12-02T11:00:18Z"
}
```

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
- `502 Bad Gateway` — spotDL nie odczytał playlisty; `error` mówi dlaczego (np. playlista prywatna albo generowana dla konta, jak Daily Mix),
- `401 Unauthorized`.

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
