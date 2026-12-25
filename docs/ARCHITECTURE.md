# MusicSync Architecture

**English** | [Polski](ARCHITECTURE.pl.md)

This document describes the solution structure, the data flow between the phone and the PC server, the REST API contract with JSON examples based on the DTOs in `MusicSync.Shared`, playlist updates (a shared `All` library plus `.m3u8` files), the built-in player (Media3, Android Auto, audio output) and how to add a new download engine (`IDownloadProvider`).

## Solution Structure (`MusicSync.sln`)

- `src/MusicSync.Shared` (`net10.0`) — shared HTTP/JSON contracts (`CreateJobRequest`, `HealthResponse`, `JobStatusResponse`, `TrackFileDto`, `PlaylistSnapshotResponse`, `PlaylistTrackDto`, `DownloadEngine`, `JobStatus`, `MusicSyncJson`, `CamelCaseEnumConverter`).
- `src/MusicSync.PcServer` (`net10.0`) — ASP.NET Core Minimal API server on Windows: `ApiKeyMiddleware` authentication, REST endpoints (`Health`, `Jobs`, `Playlists`, `Tools`), the `JobQueueService` queue, the `JobStateStore` state store, download engines (`SpotDlProvider`, `SpotifyDirectProvider`), reading the playlist contents (`PlaylistSnapshotService`, `PlaylistReader`, `PlaylistSnapshotParser`) and tool handling (`ToolBootstrapper`, `IToolUpdateRunner`, `ToolUpdateService`, `ToolAutoUpdateScheduler`).
- `src/MusicSync.AndroidApp` (`net10.0-android`) — .NET MAUI app (Android 10+): receiving links from the **Share** action (`MainActivity`), the main and settings screens (`MainViewModel`, `SettingsViewModel`), an HTTP client with `Range` resume and SHA-256 checks (`SyncApiClient`), the album and track sync orchestrator (`SyncOrchestrator`), saving to the library through `MediaStore` (`MediaStoreSaver`), playlist updates (`PlaylistUpdateService`, `LibraryIndex`, `PlaylistDiff`, `M3uWriter`, `MediaStorePlaylistWriter`), also once a day in the background (`PlaylistUpdateWorker` on WorkManager, `PlaylistAutoUpdateRunner`), moving old playlist folders into `All` (`LibraryMigrationPlan`, `LegacyTrackMatcher`, `AndroidLibraryMigrationMediaStore`) and the built-in player (`PlaybackService` on Media3, `AndroidPlaybackController`, `AutoLibraryCallback`, `AudioOutputController` — see [Player](#player-media3-android-auto-audio-output)).
- `src/MusicSync.PcTray` (`net10.0-windows`) — the Windows tray app that hosts the server, starts with Windows and shows the configuration window (access key, addresses and QR code for the phone).
- `tests/MusicSync.Shared.Tests`, `tests/MusicSync.PcServer.Tests`, `tests/MusicSync.PcTray.Tests`, `tests/MusicSync.AndroidApp.Tests`, `tests/MusicSync.Repository.Tests` — unit, contract, integration and repository tests.

## Data Flow (End-to-End)

The diagram shows an ordinary job: an album or a single track is downloaded into the `Music/MusicSync/{folder}` folder and then moved into the `All` library. A Spotify **playlist** link takes another path — through reading its contents and the `All` library (see [Playlist Updates](#playlist-updates-all-library-and-m3u8-files)).

```mermaid
sequenceDiagram
    participant U as Spotify / User
    participant App as MusicSync.AndroidApp
    participant Api as MusicSync.PcServer (REST + ApiKeyMiddleware)
    participant Q as JobQueueService (Channel<Guid>)
    participant P as IDownloadProvider (spotDl / spotifyDirect)
    participant MS as Android MediaStore (Music/MusicSync)

    U->>App: Share a link or tap "Download to phone"
    App->>Api: POST /api/jobs (X-Api-Key, CreateJobRequest)
    Api-->>App: 202 Accepted { "jobId": "..." }
    Api->>Q: Saved in JobStateStore + Channel<Guid> queue
    Q->>P: DownloadAsync(url, workDir, format, progress)
    loop Progress polling (SyncOrchestrator)
        App->>Api: GET /api/jobs/{id}
        Api-->>App: 200 OK (JobStatusResponse: queued/running/completed)
    end
    Note over P,Q: JobFileScanner computes SizeBytes + SHA-256 of the finished files
    loop For each file in the files list
        App->>MS: ContainsAsync(folder, fileName, sizeBytes)
        alt The file is not in the library yet
            App->>Api: GET /api/jobs/{id}/files/{name} (optional Range: bytes=N-)
            Api-->>App: 200 OK / 206 Partial Content
            App->>App: SHA-256 check (VerifySha256OrThrow)
            App->>MS: Save audio/mpeg to Music/MusicSync/{folder}
        end
    end
    App->>Api: DELETE /api/jobs/{id} (clean-up after saving on the phone)
    Api-->>App: 204 No Content
    App->>MS: Move the files from {folder} to All, write {name}.m3u8 (ImportJobFolderAsync)
```

### Authentication and JSON Contract

- **Authorization (`ApiKeyMiddleware`):** every HTTP request **except** `GET /api/health` must carry an `X-Api-Key` header equal to `Server:ApiKey`. The comparison is constant-time (`CryptographicOperations.FixedTimeEquals`); a missing or wrong key returns `401 Unauthorized`.
- **JSON serialization (`MusicSyncJson.Options`):**
  - property names in `camelCase` (`PropertyNamingPolicy = JsonNamingPolicy.CamelCase`),
  - enums serialized as `camelCase` text (`DownloadEngine`: `"spotDl"`, `"spotifyDirect"`; `JobStatus`: `"queued"`, `"running"`, `"completed"`, `"partiallyCompleted"`, `"failed"`; `ToolUpdateState`: `"idle"`, `"running"`, `"completed"`),
  - strict validation of required record constructor parameters and nullability annotations (`RespectRequiredConstructorParameters = true`, `RespectNullableAnnotations = true`).

## REST API Endpoints

### `GET /api/health`

Public endpoint (no `X-Api-Key` needed). Returns the server version and which download engines are ready on the PC.

**Response `200 OK` (`HealthResponse`):**

<!-- dto:HealthResponse -->
```json
{
  "serverVersion": "1.0.0",
  "spotDlAvailable": true,
  "spotifyDirectAvailable": false
}
```

### `POST /api/jobs`

Requires `X-Api-Key`. Validates the `http://` or `https://` address, the `engine` enum value and the audio format (`mp3`, `m4a`, `flac`, `opus`, `ogg`, `wav`, `aac`), then adds the job to the `JobQueueService` queue.

**Request (`CreateJobRequest`):**

<!-- dto:CreateJobRequest -->
```json
{
  "url": "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC",
  "engine": "spotDl",
  "audioFormat": "mp3",
  "folderName": "Road Trip"
}
```

(`folderName` is optional and only the phone uses it. Without it the phone gives each album or track a folder of its own, `spotify-album-{id}` or `spotify-track-{id}`; see "Albums and single tracks" in [Playlist Updates](#playlist-updates-all-library-and-m3u8-files).)

**Downloading selected playlist tracks (`trackIds`):** when updating a playlist, the phone does not order the whole playlist, only the tracks missing from the library. It then sends a list of Spotify track IDs taken from the snapshot (`GET /api/playlists/snapshot`); `url` stays the playlist link (the job context), and the server downloads only the listed tracks, without checking whether they still belong to the playlist:

```json
{
  "url": "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC",
  "engine": "spotDl",
  "audioFormat": "mp3",
  "trackIds": ["748InvlEYQiWTVFQN1okdX", "4uLU6hMCjMI75M1A2tKUQC"]
}
```

- `trackIds` omitted or `null` — the whole content of `url` is downloaded (as before),
- an empty list, more than 200 IDs (`JobsEndpoints.MaxTrackIds`) or an ID that is not 22 base62 characters — `400 Bad Request` with an error on the `trackIds` field,
- duplicates are removed; the phone splits longer lists into several jobs.

**Response `202 Accepted` (`Location: /api/jobs/{jobId}`):**

```json
{
  "jobId": "4f8a2b1c-9d3e-4a7b-8c1d-2e3f4a5b6c7d"
}
```

Error codes: `400 Bad Request` (`ValidationProblem`), `401 Unauthorized`.

### `GET /api/jobs/{id}`

Requires `X-Api-Key`. Returns the current job state. The `files` list stays empty until the engine finishes (when `JobFileScanner` has computed sizes and SHA-256 checksums).

**Response `200 OK` (`JobStatusResponse`):**

<!-- dto:JobStatusResponse -->
```json
{
  "jobId": "4f8a2b1c-9d3e-4a7b-8c1d-2e3f4a5b6c7d",
  "status": "completed",
  "totalFiles": 2,
  "readyFiles": 2,
  "lastMessage": "Downloaded 2 of 2 tracks.",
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

A single item of the `files` array:

<!-- dto:TrackFileDto -->
```json
{
  "fileName": "Axemo - Touch Me.mp3",
  "sizeBytes": 3145728,
  "sha256": "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
  "trackId": "748InvlEYQiWTVFQN1okdX"
}
```

`trackId` (optional) is the file's Spotify track ID. spotDL downloads every file with the track ID in its name (`SpotDlFileNames`). `JobFileScanner` reads the ID and removes it from the name, except where two tracks have the same artist and title (`Artist - Title [id].mp3`). A file without the ID (a custom `SpotDl:OutputTemplate`) is matched by its name to the `*.spotdl` file; when the match is not unique (or the server is older), the field is missing. The phone uses it as the key of the library index: in a playlist update job, a file without `trackId` (or with an ID outside the ordered `trackIds`) is not transferred to the phone and counts as not downloaded — the phone orders it again at the next update.

Error codes: `401 Unauthorized`, `404 Not Found`.

### `GET /api/jobs/{id}/files/{name}`

Requires `X-Api-Key`. Streams a finished audio file from the job's working folder. The path is checked by `JobsPathGuard` (path traversal protection). `enableRangeProcessing: true` is on: the `Range: bytes=N-` header is supported and returns `206 Partial Content` (or `416 Requested Range Not Satisfiable` when the offset is at the end of the file).

Response headers: the matching audio MIME type (`audio/mpeg` for `.mp3`), `Accept-Ranges: bytes`, `Content-Length`.

Error codes: `400 Bad Request` (unsafe name or path), `401 Unauthorized`, `404 Not Found`, `416 Requested Range Not Satisfiable`.

### `DELETE /api/jobs/{id}`

Requires `X-Api-Key`. Cancels a running job or deletes a finished job together with its temporary files on the PC (`JobQueueService.DeleteJob`).

Response codes:
- `204 No Content` — the job was deleted (or its cancellation was requested),
- `404 Not Found` — no job with this ID,
- `409 Conflict` — a file in the job folder is temporarily locked by the operating system,
- `401 Unauthorized`.

### Time Limits of a Job (`JobLimits`)

Jobs run one after another, so a download that hangs would block all the next ones. `JobQueueService` stops a running job when:

- for `NoProgressMinutes` (30 by default) the engine wrote no line and no file in the job folder changed,
- or the whole job runs longer than `MaxHours` (24 by default); time in the queue does not count.

The engine's process tree is ended, a file that was still being written is deleted, and the finished ones stay available: the job ends as `partiallyCompleted` (or `failed` without files) with a message in the phone's language, and the next job starts. The time when the computer sleeps does not count.

```json
{
  "JobLimits": {
    "NoProgressMinutes": 30,
    "MaxHours": 24
  }
}
```

These are the defaults; change them in `appsettings.Local.json` or the environment (`JobLimits__NoProgressMinutes`). `0` turns a limit off; a negative number stops the server at startup.

### `POST /api/tools/update`

Requires `X-Api-Key`. Starts (or returns the current state of) an asynchronous update of the CLI tools (`yt-dlp -U` and `pip install -U spotdl`), run in the background by `ToolUpdateService` (independent of how long the HTTP request lasts).

An update never runs next to a download or a playlist read (`ToolUseGate`): an update asked for meanwhile waits for them and runs before the next job, a job created during an update stays `queued` until it ends, and a playlist read (`GET /api/playlists/snapshot`) answers `202` until then. Downloads and playlist reads do run next to each other. An update is stopped after 10 minutes, so a hung one does not block the others. While the update waits, `state` is `running` and `waitingForDownload` is `true` (missing or `null` otherwise).

On Linux, where the tools belong to the container image or the system, nothing is run: the answer is `200 OK` with `state` `completed`, `succeeded` `false`, `managedOutside` `true` and an `errorMessage` that says how to update them. Setting `Tools:AutoUpdate:Enabled` to `true` lets the server update them itself.

**Response `202 Accepted` (`Location: /api/tools/update/status`, model `ToolUpdateStatus`):**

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

Requires `X-Api-Key`. Returns the current or last tool update result (`ToolUpdateStatus` plus `ToolCommandResult` results for `ytDlp` and `spotDl`).

**Response `200 OK`:**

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

`automatic` tells whether the current or last run was started by the schedule (`true`) or by an HTTP request (`false`); `nextAutomaticRunAtUtc` is the time of the next automatic attempt, or `null` when the schedule is off.

### Automatic Tool Updates (`Tools:AutoUpdate`)

The server runs the same update (`yt-dlp -U` and `pip install -U spotdl`) on its own, on a schedule kept by `ToolAutoUpdateScheduler`:

- the first attempt comes `StartupDelayMinutes` after the server starts (5 minutes by default), the next ones every `IntervalMinutes` (1440 = 24 h by default),
- when `JobQueueService` has a queued or running job, the run waits until the queue is empty (checking every 30 s) and only then starts,
- the update is done by the same `ToolUpdateService`, so a manual `POST /api/tools/update` during an automatic run (and the other way round) does not start a second run,
- the result of every run goes to the server log and to `GET /api/tools/update/status`,
- a tool error or an unexpected exception is recorded and stops neither the server nor the next runs.

Configuration in `appsettings.json` (can be overridden in `appsettings.Local.json`):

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

`IntervalMinutes` must be positive and `StartupDelayMinutes` must not be negative; wrong values stop the server at startup (`OptionsValidationException`). `Enabled` is not set there: the schedule is on by default on Windows and off on Linux, where the tools come from the system or the container image. `Tools:AutoUpdate:Enabled` in `appsettings.Local.json` or the environment (`Tools__AutoUpdate__Enabled`) overrides that; `false` turns off only the schedule — a manual `POST /api/tools/update` still works on Windows.

### `GET /api/playlists/snapshot`

Requires `X-Api-Key`; the `url` parameter is a Spotify playlist link. Returns the current playlist contents (Spotify track IDs in playlist order) — the basis of playlist updates on the phone. The server runs `spotdl save <url> --save-file … --lyrics` in the background (an empty `--lyrics` turns off the lyrics search) and reads the saved `.spotdl` file (`PlaylistReader`, `PlaylistSnapshotParser`). Reading takes from tens of seconds to a few minutes (Spotify throttles requests), so the answer is asynchronous (`PlaylistSnapshotService`): one playlist is read at a time, a result is cached for 10 min and an error for 60 s (`PlaylistSnapshot:*` in the configuration), and one read is limited to 15 min.

The link is normalized to `https://open.spotify.com/playlist/{id}` (`?si=…` parameters and the `intl-xx` prefix are dropped).

Response codes:
- `202 Accepted` + `Retry-After: 5` — reading is in progress; ask again with the same address: `{ "state": "running", "message": "…" }`,
- `200 OK` — model `PlaylistSnapshotResponse`:

```json
{
  "url": "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC",
  "name": "My playlist no. 1",
  "tracks": [
    { "trackId": "748InvlEYQiWTVFQN1okdX", "title": "Title", "artists": ["Artist"], "album": "Album", "durationSeconds": 98 }
  ]
}
```

- `400 Bad Request` — `url` is not a Spotify playlist link: `{ "error": "…" }`,
- `502 Bad Gateway` — spotDL could not read the playlist; `error` says why (for example a private playlist or one generated for an account, like Daily Mix); an empty track list is also reported this way, so the phone keeps its saved playlist,
- `401 Unauthorized`.

## Playlist Updates (`All` Library and `.m3u8` Files)

Spotify playlists are no longer copied into separate folders. Each track is stored on the phone **once**, in a shared library, and a playlist is an `.m3u8` file with paths to those files:

```text
Music/MusicSync/
├── All/                                   ← every track once (MediaStore, RELATIVE_PATH = Music/MusicSync/All/)
│   ├── Axemo - Touch Me.mp3
│   └── PUMPSOUND - ROSES.mp3
├── Road Trip.m3u8                         ← playlist: #EXTM3U, #EXTINF + relative paths "All/<file>"
└── Chill.m3u8
```

- **Library index** (`LibraryIndex`, the `library-index.json` file in the app's private folder) keeps the tracks (`trackId` → file name in `All`, title, artists, album, duration, size, SHA-256) and the synced playlists (link, name, `trackIds` in Spotify order, `.m3u8` file name, number of tracks added and removed at the last update). The key is the Spotify track ID, so a track that is on two playlists is downloaded once and both `.m3u8` lists point to the same file.
- **The `.m3u8` file** (`M3uWriter`) is UTF-8 without BOM with relative `All/<file>` paths (using `/`), so a player finds the files wherever the storage is mounted. The name comes from the Spotify playlist name (forbidden characters are replaced); two different playlists with the same name get a suffix with the first 6 characters of the playlist ID, for example `Chill (37i9dQ).m3u8`. Writing and deleting go through `MediaStore` (`MediaStorePlaylistWriter`), without access to the whole storage.
- **Difference** (`PlaylistDiff`) compares the saved playlist and the index with the current snapshot: tracks to download (not in `All`), tracks reused from the library without downloading (already there from another playlist), added, removed and reordered tracks. The `.m3u8` file is rewritten only when the contents, order or name change, or after missing files were downloaded — without changes, players do not need to rescan it.
- **Tracks removed from the playlist in Spotify** disappear from its `.m3u8`, but the file stays in `All`: an update never deletes tracks. Only deleting a playlist on the phone can delete its tracks, when the user chooses that (`PlaylistDeletion`). Tracks that are no longer on any playlist are shown on the main screen as "Tracks outside playlists: N (they stay in Music/MusicSync/All)".
- **Renaming a playlist in Spotify** — a new `.m3u8` file with the new name is created and the old one is deleted.
- **Moving old folders** (`LibraryMigrationPlan`, `AndroidLibraryMigrationMediaStore`): at the first start of the new version, files from `Music/MusicSync/<playlist>/` are moved into `All` by changing `RELATIVE_PATH` (no bytes are copied) and get a temporary `legacy:…` ID; the folder becomes a `legacy-folder:…` entry with its own `.m3u8`. At the first update of that playlist from a Spotify link, `LegacyTrackMatcher` replaces the temporary IDs with Spotify IDs (a unique match by artist and title), and the old folder entry is replaced by the Spotify playlist — without downloading those tracks again.
- **Starting:** sharing a playlist link to MusicSync adds it to the index and downloads it right away (`AddPlaylistAsync`); the **Update playlists** button on the **Add playlist** tab updates all playlists from the index one after another (`UpdateAllAsync`). An error in one playlist (for example the PC could not read its contents) does not stop the others. Albums and single tracks go through an ordinary job (diagram above) and are not updated.
- **Albums and single tracks** (`ImportJobFolderAsync`): when a job has saved its files, also after a cancel or an error, `SyncOrchestrator.FilesSaved` starts the same move as for old folders, in the same queue as playlist updates. If the app is closed before that, the next start does it. A folder the user named becomes an entry with that name. A `spotify-album-{id}` or `spotify-track-{id}` folder (`LibraryMigrationPlan.BuildJobFolder`) becomes an entry with the Spotify link, named after the album tag or "Artist - Title"; the same link downloaded again finds that entry and adds no second copies. Such entries (`IsFromJob`, `IsAlbumOrTrackUrl`) are never read from the PC, and a shared playlist does not replace them.
- **Automatic update in the background** (`PlaylistAutoUpdateRunner`, `PlaylistUpdateWorker`, `WorkManagerPlaylistScheduler`): on by default; a periodic WorkManager job `musicsync-playlist-auto-update` once a day, with the only condition "any network is available" (no Wi-Fi or charging requirement). `MainApplication.OnCreate` schedules it at every app start (`ExistingPeriodicWorkPolicy.Update`, no duplicates) or cancels it, depending on the switch. A run:
  1. switch off → stop; no PC address or key in Settings → stop without an error;
  2. `GET /api/health` with a 20 s limit — PC off or the phone outside the home network → result `Retry` without a message for the user; WorkManager retries with a linearly growing delay (first after 30 min), and the next daily run comes anyway;
  3. `UpdateAllAsync` (the same code as the button), then the date and a summary are saved in `Preferences` (`musicsync.playlists.auto_update_last_utc`, `…_last_summary`);
  4. a notification (channel "Playlist changes") **only** when some playlist changed: title "MusicSync — playlists updated", text for example `Road Trip: +3, −1 · Chill: +1, −0`; playlists with an error are left out of the text (their state is shown on the **Add playlist** tab).
  
  The **Settings** screen has a **Playlists** section: the switch "Update playlists automatically once a day" (saved in `Preferences`, and the job is scheduled or cancelled right away) and the date of the last automatic update with its summary. HyperOS/MIUI may delay background jobs without Autostart and the **No restrictions** battery setting ([SETUP_XIAOMI](SETUP_XIAOMI.md), section 2).

```mermaid
sequenceDiagram
    participant U as User
    participant App as PlaylistUpdateService (phone)
    participant Idx as library-index.json
    participant Api as MusicSync.PcServer
    participant MS as MediaStore (Music/MusicSync)

    U->>App: Share a playlist link / "Update playlists"
    App->>Idx: LoadAsync (tracks in All + playlists)
    loop For each playlist in the index
        loop Until reading is finished
            App->>Api: GET /api/playlists/snapshot?url=…
            Api-->>App: 202 Accepted (running, Retry-After) or 200 OK (PlaylistSnapshotResponse)
        end
        App->>App: LegacyTrackMatcher.ReconcileWithSnapshot + PlaylistDiff.Compute
        opt Some tracks are not in All (batches of ≤ 200)
            App->>Api: POST /api/jobs { url, trackIds: [missing] }
            loop Polling
                App->>Api: GET /api/jobs/{id}
            end
            loop Files with a trackId from the list
                App->>Api: GET /api/jobs/{id}/files/{name}
                App->>MS: Save to Music/MusicSync/All
                App->>Idx: UpsertTrack (trackId → file)
            end
            App->>Api: DELETE /api/jobs/{id}
        end
        opt Contents, order or name changed, or something was downloaded
            App->>MS: Save {Playlist}.m3u8 (All/… paths), delete the old file after a rename
        end
        App->>Idx: UpsertPlaylist (trackIds in order, +added, −removed) + SaveAsync
    end
    App-->>U: "Updated N/M playlists: …" (removed tracks stay in All)
```

## Player (Media3, Android Auto, Audio Output)

The app has its own offline player; an external player is no longer needed (`.m3u8` files still work in Poweramp, VLC or Musicolet). The **Player** tab is the start screen; next to it are **Add playlist** (the former main screen with Spotify links) and **Settings**.

**Library for playback.** `PlayerLibrary` builds playlists and tracks from the `library-index.json` index (the same one the playlist update keeps) and from `MediaStore` (`MediaStoreTrackFileResolver` looks for the track file in `Music/MusicSync/All`). A track without a file on the phone is not shown. The library is read on demand (`IPlayerLibraryProvider`), so the screen sees the result of **Update playlists** without a restart. Files from a previous installation of the app belong to another owner in `MediaStore` — to see them, the app asks for `READ_MEDIA_AUDIO` (Android 13+; `READ_EXTERNAL_STORAGE` up to Android 12), and without permission it shows a banner with a button (`MediaPermissionPrompt`).

**Screens.** `PlayerHomeViewModel` (playlist tiles, "Recently played", the playlist list), `SearchViewModel` (`LibrarySearch`: title, artist, playlist, ignoring Polish diacritics and letter case), `PlaylistDetailViewModel` (track list, play from the chosen track, shuffle), the current track bar `MiniPlayerViewModel` above the tabs, the full screen `NowPlayingViewModel` (cover, seeking, shuffle / repeat) and the queue `QueueViewModel` (next tracks in play order, jump to the chosen one).

**Engine.** `PlaybackService` is a Media3 `MediaLibraryService` with one shared `ExoPlayer`. Media3 itself shows the media notification and the lock screen controls, keeps the service in the foreground (`foregroundServiceType="mediaPlayback"`) while playing and handles headset buttons. ExoPlayer holds audio focus (pause during a call, ducking during navigation) and pauses when headphones are unplugged (`SetHandleAudioBecomingNoisy`). `AndroidPlaybackController` (`IPlaybackController`) is the only place that controls the player — the phone screens and Android Auto use the same queue (`PlaybackQueue`: order, shuffle, repeat).

**State on disk** (the app data folder, outside `Music/`):

| File | Contents | Purpose |
|------|----------|---------|
| `library-index.json` | playlists, tracks (Spotify ID), file names in `All` | library and playlist updates |
| `playback-queue.json` | queue, current track, position, shuffle / repeat | resume after a restart (`PlaybackRestoreInitializer`) |
| `playback-history.json` | up to 20 recently played playlists and tracks (`PlaybackHistory`) | "Recently played" on the phone and in Android Auto |

**Android Auto.** The service has the `androidx.media3.session.MediaLibraryService` and `android.media.browse.MediaBrowserService` filters, and the manifest has a `com.google.android.gms.car.application` entry — this makes MusicSync appear in the car as a media app. `AutoLibraryCallback` turns `BrowseTree` nodes (no Android dependency, unit tested) into Media3 items:

```
root
├── recent        "Recently played" (from playback-history.json)
├── playlists     "Playlists" → playlist|<id> → track|<id>
└── playlist|all-tracks  "All tracks" → track|<id>
```

Node IDs are stable, so the car can remember them. Choosing a track in a playlist plays the whole playlist from that track, through the same controller as on the phone (the same history and resume). Voice and keyboard search in the car (`OnSearch` / `OnGetSearchResult`) uses `LibrarySearch`. An app installed outside the Play Store appears in Android Auto only after **Unknown sources** is turned on in the Android Auto developer settings ([SETUP_XIAOMI](SETUP_XIAOMI.md#44-android-auto)).

**Audio output.** `AudioOutputController` (no Android dependency) keeps the list of outputs and the current output; `AndroidAudioOutputPlatform` reads them from `AudioManager.GetDevices` (speaker, wired, Bluetooth A2DP / LE, USB), listens for connections (`AudioDeviceCallback`) and route changes (`MediaRouter`). A button on the current track bar and on the full screen opens the system output picker (`SystemOutputSwitcherDialogController`); when the system does not show it, the app opens its own sheet (`AudioOutputSheet`) and routes the sound through `ExoPlayer.setPreferredAudioDevice`. The icon has the accent colour when the sound does not go through the speaker; disconnecting the chosen device returns to the default output.

## Adding a New `IDownloadProvider`

The `JobQueueService` queue uses the Strategy pattern with keyed DI (`IDownloadProvider` registered for a `DownloadEngine` enum value). To add a new engine:

1. **Extend the `DownloadEngine` enum** in `src/MusicSync.Shared/DownloadEngine.cs` (the `[JsonConverter(typeof(CamelCaseEnumConverter<DownloadEngine>))]` attribute maps it to `camelCase` in JSON automatically).
2. **Implement `IDownloadProvider`** in `src/MusicSync.PcServer/Providers/` (use `SpotDlProvider` or `SpotifyDirectProvider` as a model):
   - set the `Engine` property to the new `DownloadEngine` value,
   - in `DownloadAsync(url, outputDirectory, audioFormat, progress, cancellationToken)`, write the finished files to `outputDirectory`, report progress with `progress?.Report(new DownloadProgress(total, ready, message))`, respect `cancellationToken` and return `DownloadResult(DownloadOutcome, totalFiles, lastMessage)`.
   - you do not need to compute the SHA-256 of the files — `JobFileScanner.ScanAsync(workingDirectory)` does it automatically after `DownloadAsync` returns.
3. **Register the provider in DI** in `src/MusicSync.PcServer/Program.cs` with `builder.Services.AddDownloadProvider<MyProvider>(DownloadEngine.MyEngine)` (from `JobServiceCollectionExtensions`) or `AddKeyedSingleton<IDownloadProvider>(DownloadEngine.MyEngine, ...)`.
4. **Add readiness detection in `/api/health` and tests:**
   - extend `IEngineAvailabilityProbe` (`ToolEngineAvailabilityProbe`) and `HealthResponse` if the mobile client should see whether the new engine is available,
   - add unit and integration tests in `tests/MusicSync.PcServer.Tests/`.
