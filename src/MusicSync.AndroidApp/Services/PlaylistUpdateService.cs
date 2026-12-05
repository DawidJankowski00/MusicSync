using MusicSync.AndroidApp.Media;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Services;

/// <summary>Wspólna biblioteka utworów <c>Music/MusicSync/All</c> (na Androidzie: MediaStore).</summary>
public interface IPlaylistTrackLibrary
{
    /// <summary>
    /// Zapisuje utwór w bibliotece i zwraca nazwę pliku, pod którą naprawdę leży (po oczyszczeniu nazwy;
    /// także gdy identyczny plik już był i zapis pominięto) — ta nazwa trafia do indeksu i do <c>.m3u8</c>.
    /// </summary>
    Task<string> SaveTrackAsync(Stream content, string fileName, string mimeType, CancellationToken cancellationToken = default);
}

/// <summary>Pliki playlist <c>.m3u8</c> w <c>Music/MusicSync</c> (na Androidzie: MediaStore).</summary>
public interface IPlaylistFileStore
{
    /// <summary>
    /// Tworzy albo nadpisuje plik playlisty i zwraca nazwę, pod którą naprawdę leży (MediaStore może dodać
    /// „ (1)”, gdy plik o tej nazwie należy do innej instalacji aplikacji); ta nazwa trafia do indeksu.
    /// </summary>
    Task<string> WriteAsync(string fileName, string content, CancellationToken cancellationToken = default);

    /// <summary>Usuwa własny plik playlisty (po zmianie nazwy playlisty); brak pliku nie jest błędem.</summary>
    Task DeleteAsync(string fileName, CancellationToken cancellationToken = default);
}

public enum PlaylistUpdateOutcome
{
    /// <summary>Skład się nie zmienił; plik .m3u8 zostawiony bez zmian.</summary>
    Unchanged,

    /// <summary>Nowe utwory pobrane i/lub plik .m3u8 przepisany.</summary>
    Updated,

    /// <summary>Plik .m3u8 przepisany, ale części nowych utworów nie udało się pobrać (spróbujemy przy następnej aktualizacji).</summary>
    PartiallyUpdated,

    /// <summary>Playlisty nie udało się zaktualizować (np. PC nie odczytał składu); pozostałe playlisty idą dalej.</summary>
    Failed
}

/// <summary>Wynik aktualizacji jednej playlisty.</summary>
public sealed record PlaylistUpdateResult(
    string Url,
    string Name,
    PlaylistUpdateOutcome Outcome,
    int AddedCount = 0,
    int RemovedCount = 0,
    int DownloadedCount = 0,
    int FailedDownloads = 0,
    string? Error = null);

/// <summary>Ustawienia przebiegu aktualizacji playlist.</summary>
public sealed class PlaylistUpdateOptions
{
    /// <summary>Folder plików tymczasowych (pobieranie z PC przed zapisem do MediaStore).</summary>
    public string TempDirectory { get; init; } = Path.Combine(Path.GetTempPath(), "musicsync-playlist-update");

    /// <summary>Jak długo czekać na odczyt składu playlisty przez PC (spotDL potrzebuje 40 s – kilku minut).</summary>
    public TimeSpan SnapshotTimeout { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>Odstęp odpytywania zadania pobierania nowych utworów.</summary>
    public TimeSpan JobPollInterval { get; init; } = TimeSpan.FromSeconds(2.5);

    /// <summary>Najdłuższy czas oczekiwania na jedno zadanie pobierania.</summary>
    public TimeSpan JobTimeout { get; init; } = TimeSpan.FromHours(3);

    /// <summary>Ponawianie pobierania pliku z PC (jak w <see cref="SyncOrchestrator"/>).</summary>
    public RetryPolicy DownloadRetry { get; init; } = new();

    public DownloadEngine Engine { get; init; } = DownloadEngine.SpotDl;

    public string AudioFormat { get; init; } = "mp3";

    /// <summary>Limit identyfikatorów w jednym zleceniu (serwer przyjmuje najwyżej 200).</summary>
    public int MaxTrackIdsPerJob { get; init; } = 200;
}

/// <summary>
/// Aktualizacja żywych playlist: dla każdej playlisty z indeksu (albo nowo udostępnionej) odczytuje skład
/// z PC, liczy różnicę (<see cref="PlaylistDiff"/>), zleca PC tylko brakujące utwory (po Spotify ID),
/// zapisuje je w <c>Music/MusicSync/All</c>, przepisuje plik <c>.m3u8</c> i zapisuje indeks.
/// Utwory usunięte z playlisty zostają w All (decyzja Q4: bez kasowania i bez playlisty „Inne”).
/// Błąd jednej playlisty nie zatrzymuje pozostałych. Bez referencji do MAUI — testowane w net10.0.
/// </summary>
public sealed class PlaylistUpdateService
{
    private const string NotificationTitle = "MusicSync — aktualizacja playlist";

    private readonly ISyncApiClient _client;
    private readonly ILibraryIndexStore _store;
    private readonly IPlaylistTrackLibrary _library;
    private readonly IPlaylistFileStore _playlistFiles;
    private readonly PlaylistUpdateOptions _options;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly ISyncForegroundService _foreground;
    private readonly TimeProvider _time;
    private readonly ILibraryMigrationMediaStore? _legacyMigration;
    private readonly SemaphoreSlim _runGate = new(1, 1);
    private readonly Lock _stateLock = new();

    private IReadOnlyList<SyncedPlaylistEntry> _playlists = [];
    private IReadOnlyList<PlaylistUpdateResult> _lastResults = [];
    private int _unassignedTrackCount;
    private int _runningCount;
    private string _statusMessage = string.Empty;
    private bool _migrationAttempted;

    public PlaylistUpdateService(
        ISyncApiClient client,
        ILibraryIndexStore store,
        IPlaylistTrackLibrary library,
        IPlaylistFileStore playlistFiles,
        PlaylistUpdateOptions? options = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        ISyncForegroundService? foregroundService = null,
        TimeProvider? timeProvider = null,
        ILibraryMigrationMediaStore? legacyMigration = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _playlistFiles = playlistFiles ?? throw new ArgumentNullException(nameof(playlistFiles));
        _options = options ?? new PlaylistUpdateOptions();
        _delay = delay ?? Task.Delay;
        _foreground = foregroundService ?? NullSyncForegroundService.Instance;
        _time = timeProvider ?? TimeProvider.System;
        _legacyMigration = legacyMigration;
    }

    /// <summary>Stan zmienił się (lista playlist, komunikat, praca w toku); zdarzenie przychodzi z wątku tła.</summary>
    public event EventHandler? Changed;

    /// <summary>Zsynchronizowane playlisty z ostatnio wczytanego indeksu.</summary>
    public IReadOnlyList<SyncedPlaylistEntry> Playlists
    {
        get { lock (_stateLock) { return _playlists; } }
    }

    /// <summary>Wyniki ostatniej aktualizacji (po jednym na playlistę).</summary>
    public IReadOnlyList<PlaylistUpdateResult> LastResults
    {
        get { lock (_stateLock) { return _lastResults; } }
    }

    /// <summary>Utwory w All, których nie ma na żadnej playliście (zostają w bibliotece — Q4).</summary>
    public int UnassignedTrackCount
    {
        get { lock (_stateLock) { return _unassignedTrackCount; } }
    }

    public bool IsRunning
    {
        get { lock (_stateLock) { return _runningCount > 0; } }
    }

    public string StatusMessage
    {
        get { lock (_stateLock) { return _statusMessage; } }
    }

    /// <summary>Czy w tym uruchomieniu aplikacji trzeba jeszcze przenieść stare foldery playlist do All.</summary>
    public bool NeedsMigration
    {
        get { lock (_stateLock) { return _legacyMigration is not null && !_migrationAttempted; } }
    }

    /// <summary>
    /// Przy starcie aplikacji: przenosi stare foldery playlist (<c>Music/MusicSync/&lt;folder&gt;</c>) do All
    /// i tworzy dla nich pliki <c>.m3u8</c> (<see cref="LibraryMigrationRunner"/>). Idzie przez tę samą kolejkę
    /// co aktualizacje, bo obie prace zapisują ten sam indeks biblioteki. Raz na uruchomienie aplikacji.
    /// </summary>
    public async Task MigrateLegacyFoldersAsync(CancellationToken cancellationToken = default)
    {
        if (!NeedsMigration)
        {
            return;
        }

        await RunAsync(newPlaylistUrl: null, cancellationToken, migrationOnly: true).ConfigureAwait(false);
    }

    /// <summary>Wczytuje indeks, żeby pokazać listę playlist (bez łączenia z PC).</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var index = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
            Publish(index);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SetStatus($"Nie udało się wczytać listy playlist: {ex.Message}");
        }
    }

    /// <summary>Aktualizuje wszystkie playlisty z indeksu (przycisk „Aktualizuj playlisty”).</summary>
    public Task<IReadOnlyList<PlaylistUpdateResult>> UpdateAllAsync(CancellationToken cancellationToken = default) =>
        RunAsync(newPlaylistUrl: null, cancellationToken);

    /// <summary>
    /// Nowo udostępniona playlista: dopisuje ją do indeksu i od razu pobiera jej utwory do All
    /// oraz tworzy plik <c>.m3u8</c> nazwany jak playlista (dawny folder playlisty).
    /// Gdy playlista już jest w indeksie, po prostu ją aktualizuje.
    /// </summary>
    public async Task<PlaylistUpdateResult> AddPlaylistAsync(string playlistUrl, CancellationToken cancellationToken = default)
    {
        var normalized = LibraryIndex.NormalizePlaylistUrl(playlistUrl);
        if (string.IsNullOrEmpty(normalized))
        {
            throw new ArgumentException("Podaj adres playlisty Spotify.", nameof(playlistUrl));
        }

        var results = await RunAsync(normalized, cancellationToken).ConfigureAwait(false);
        return results.Count > 0
            ? results[0]
            : new PlaylistUpdateResult(normalized, normalized, PlaylistUpdateOutcome.Failed, Error: StatusMessage);
    }

    private async Task<IReadOnlyList<PlaylistUpdateResult>> RunAsync(
        string? newPlaylistUrl,
        CancellationToken cancellationToken,
        bool migrationOnly = false)
    {
        lock (_stateLock)
        {
            _runningCount++;
        }

        OnChanged();
        var acquired = false;
        try
        {
            // Kolejne uruchomienie (np. udostępnienie playlisty w trakcie aktualizacji) czeka na swoją kolej.
            // Anulowanie w kolejce też musi zdjąć licznik pracy (finally poniżej), inaczej IsRunning zostaje true.
            await _runGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;

            // Migracja przed pierwszą aktualizacją, żeby stare utwory były już w indeksie (inaczej pobralibyśmy je drugi raz).
            await MigrateIfNeededAsync(cancellationToken).ConfigureAwait(false);
            if (migrationOnly)
            {
                return [];
            }

            LibraryIndex index;
            try
            {
                index = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Uszkodzony indeks jest odkładany przez magazyn jako kopia; nie aktualizujemy na pustym,
                // bo pobralibyśmy całą bibliotekę jeszcze raz.
                SetStatus($"Nie udało się wczytać indeksu biblioteki: {ex.Message}");
                return [];
            }

            Publish(index);
            // Wpisy „legacy-folder:” (stare foldery po migracji) nie mają adresu Spotify — PC odpowiedziałby 400.
            // Łączą się z playlistą Spotify dopiero, gdy użytkownik ją udostępni (UpdateOneAsync).
            var legacyCount = index.Playlists.Count(p => LibraryMigrationPlan.IsLegacyPlaylistUrl(p.Url));
            var urls = newPlaylistUrl is null
                ? index.Playlists.Select(p => p.Url).Where(url => !LibraryMigrationPlan.IsLegacyPlaylistUrl(url)).ToList()
                : [newPlaylistUrl];
            if (urls.Count == 0)
            {
                SetStatus(legacyCount > 0
                    ? $"Stare foldery playlist ({legacyCount}) nie mają adresu Spotify. Udostępnij playlistę ze Spotify, żeby ją połączyć i aktualizować."
                    : "Brak zsynchronizowanych playlist. Udostępnij playlistę ze Spotify, żeby ją dodać.");
                return [];
            }

            var results = new List<PlaylistUpdateResult>(urls.Count);
            for (var i = 0; i < urls.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = await UpdateOneAsync(index, urls[i], i, urls.Count, cancellationToken).ConfigureAwait(false);
                results.Add(result);
                Publish(index);
            }

            lock (_stateLock)
            {
                _lastResults = results;
            }

            SetStatus(Summarize(results));
            return results;
        }
        finally
        {
            if (acquired)
            {
                _runGate.Release();
            }

            bool last;
            lock (_stateLock)
            {
                _runningCount--;
                last = _runningCount == 0;
            }

            if (last)
            {
                TryForeground(null);
            }

            OnChanged();
        }
    }

    private async Task<PlaylistUpdateResult> UpdateOneAsync(
        LibraryIndex index,
        string url,
        int position,
        int count,
        CancellationToken cancellationToken)
    {
        var previous = index.FindPlaylistByUrl(url);
        var displayName = previous?.Name is { Length: > 0 } name ? name : url;
        var downloaded = 0;
        var failedDownloads = 0;
        SyncedPlaylistEntry? replacedLegacy = null;
        try
        {
            Report(position, count, displayName, "PC odczytuje skład playlisty…");
            var snapshot = await WaitForSnapshotAsync(url, position, count, displayName, cancellationToken).ConfigureAwait(false);

            // Utwory przeniesione ze starych folderów mają tymczasowe ID „legacy:…”; jednoznaczne dopasowanie
            // po wykonawcy i tytule podmienia je na Spotify ID, więc różnica nie zleci ich PC drugi raz.
            LegacyTrackMatcher.ReconcileWithSnapshot(index, snapshot);
            var diff = PlaylistDiff.Compute(index, snapshot);
            displayName = diff.PlaylistName.Length > 0 ? diff.PlaylistName : displayName;

            if (diff.TracksToDownload.Count > 0)
            {
                (downloaded, failedDownloads) = await DownloadNewTracksAsync(index, diff, position, count, cancellationToken)
                    .ConfigureAwait(false);
            }

            // Stary folder tej playlisty (wpis „legacy-folder:” z migracji) zastępujemy wpisem Spotify i jego .m3u8.
            // Zdjęty z indeksu przed wyborem nazwy, żeby nowy plik mógł przejąć nazwę starego zamiast dostać sufiks.
            replacedLegacy = FindLegacyPlaylistToReplace(index, diff);
            if (replacedLegacy is not null)
            {
                index.RemovePlaylist(replacedLegacy.Url);
            }

            var previousFileName = previous is null
                ? null
                : previous.FileName ?? M3uWriter.BuildPlaylistFileName(previous.Name);
            // Bez zmiany nazwy w Spotify zostaje nazwa, pod którą plik naprawdę leży (MediaStore mógł nadać
            // „Chill (1).m3u8”, gdy „Chill.m3u8” należał do innej instalacji) — przeliczenie dałoby co raz nowy plik.
            var fileName = previous?.FileName is { Length: > 0 } storedName &&
                           string.Equals(previous.Name, diff.PlaylistName, StringComparison.Ordinal)
                ? storedName
                : previous is null &&
                  replacedLegacy?.FileName is { Length: > 0 } legacyStoredName &&
                  string.Equals(
                      MediaStoreNames.SanitizeFolderName(replacedLegacy.Name),
                      MediaStoreNames.SanitizeFolderName(diff.PlaylistName),
                      StringComparison.OrdinalIgnoreCase)
                    // Ten sam folder i ta sama nazwa: nadpisujemy stary plik (także „X (1).m3u8” nadany przez MediaStore).
                    ? legacyStoredName
                    : M3uWriter.ResolvePlaylistFileName(index, diff.PlaylistUrl, diff.PlaylistName);
            var renamed = previousFileName is not null &&
                          !string.Equals(previousFileName, fileName, StringComparison.OrdinalIgnoreCase);

            // Przepisujemy .m3u8 przy każdej zmianie składu (nowe, usunięte, kolejność, nazwa) i po pobraniu
            // brakujących plików; bez zmian zostawiamy plik, żeby odtwarzacze nie przeskanowywały go niepotrzebnie.
            var rewrite = diff.PlaylistFileChanged || downloaded > 0 || renamed || replacedLegacy is not null;
            if (rewrite)
            {
                Report(position, count, displayName, "Zapisuję plik playlisty…");
                var content = M3uWriter.FormatForPlaylist(index, diff.OrderedTrackIds);
                var written = await _playlistFiles.WriteAsync(fileName, content, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(written))
                {
                    fileName = written;
                }

                if (previousFileName is not null &&
                    !string.Equals(previousFileName, fileName, StringComparison.OrdinalIgnoreCase))
                {
                    await TryDeleteOldPlaylistFileAsync(previousFileName, cancellationToken).ConfigureAwait(false);
                }

                if (replacedLegacy is not null)
                {
                    var legacyFileName = replacedLegacy.FileName ?? M3uWriter.BuildPlaylistFileName(replacedLegacy.Name);
                    if (!string.Equals(legacyFileName, fileName, StringComparison.OrdinalIgnoreCase))
                    {
                        await TryDeleteOldPlaylistFileAsync(legacyFileName, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            index.UpsertPlaylist(new SyncedPlaylistEntry(
                diff.PlaylistUrl,
                diff.PlaylistName,
                diff.OrderedTrackIds.ToList(),
                _time.GetUtcNow(),
                diff.AddedTrackIds.Count,
                diff.RemovedTrackIds.Count,
                fileName));
            await _store.SaveAsync(index, cancellationToken).ConfigureAwait(false);

            var outcome = failedDownloads > 0
                ? PlaylistUpdateOutcome.PartiallyUpdated
                : rewrite ? PlaylistUpdateOutcome.Updated : PlaylistUpdateOutcome.Unchanged;
            return new PlaylistUpdateResult(
                diff.PlaylistUrl,
                diff.PlaylistName,
                outcome,
                diff.AddedTrackIds.Count,
                diff.RemovedTrackIds.Count,
                downloaded,
                failedDownloads,
                failedDownloads > 0 ? $"Nie pobrano {failedDownloads} utworów; spróbuję przy następnej aktualizacji." : null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (replacedLegacy is not null && index.FindPlaylistByUrl(replacedLegacy.Url) is null)
            {
                // Nowy .m3u8 nie powstał — stary folder zostaje na liście do następnej próby.
                index.UpsertPlaylist(replacedLegacy);
            }

            // Utwory pobrane przed błędem są już w zapisanym indeksie (zapis po każdej paczce w DownloadNewTracksAsync),
            // więc następna próba nie pobierze ich drugi raz.
            return new PlaylistUpdateResult(
                LibraryIndex.NormalizePlaylistUrl(url),
                displayName,
                PlaylistUpdateOutcome.Failed,
                DownloadedCount: downloaded,
                FailedDownloads: failedDownloads,
                Error: ex.Message);
        }
    }

    /// <summary>
    /// Wpis „legacy-folder:” odpowiadający tej playliście: folder nazwany jak playlista albo folder, którego
    /// wszystkie utwory (po dopasowaniu ID) są w aktualnym składzie. Inne stare foldery zostają nietknięte.
    /// </summary>
    internal static SyncedPlaylistEntry? FindLegacyPlaylistToReplace(LibraryIndex index, PlaylistDiffResult diff)
    {
        var wantedName = MediaStoreNames.SanitizeFolderName(diff.PlaylistName);
        var snapshotIds = new HashSet<string>(diff.OrderedTrackIds, StringComparer.Ordinal);
        SyncedPlaylistEntry? covered = null;
        foreach (var entry in index.Playlists)
        {
            if (!LibraryMigrationPlan.IsLegacyPlaylistUrl(entry.Url))
            {
                continue;
            }

            if (string.Equals(MediaStoreNames.SanitizeFolderName(entry.Name), wantedName, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }

            if (covered is null && entry.TrackIds.Count > 0 && entry.TrackIds.All(snapshotIds.Contains))
            {
                covered = entry;
            }
        }

        return covered;
    }

    private async Task MigrateIfNeededAsync(CancellationToken cancellationToken)
    {
        lock (_stateLock)
        {
            if (_legacyMigration is null || _migrationAttempted)
            {
                return;
            }
        }

        SetStatus("Przenoszę stare foldery playlist do Music/MusicSync/All…");
        try
        {
            var report = await LibraryMigrationRunner.RunAsync(_legacyMigration, _store, _time, cancellationToken)
                .ConfigureAwait(false);
            SetStatus(DescribeMigration(report));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Migracja nie może zablokować aktualizacji; spróbujemy znowu przy następnym starcie aplikacji.
            SetStatus($"Nie udało się przenieść starych folderów playlist: {ex.Message}");
        }

        lock (_stateLock)
        {
            _migrationAttempted = true;
        }

        try
        {
            Publish(await _store.LoadAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine($"Playlist update: reload after migration: {ex.Message}");
        }
    }

    internal static string DescribeMigration(LibraryMigrationReport report)
    {
        if (!report.HadWork)
        {
            return string.Empty;
        }

        var text = $"Przeniesiono ze starych folderów do Music/MusicSync/All: {report.MovedCount} utworów, " +
                   $"playlist .m3u8: {report.PlaylistsWritten}, usuniętych duplikatów: {report.DeduplicatedCount}.";
        if (report.Errors.Count > 0)
        {
            // Najczęstsza przyczyna: plik zapisała poprzednia instalacja aplikacji, a Android pozwala zmieniać tylko
            // własne pliki (bez prośby o zgodę createWriteRequest). Taki plik zostaje w starym folderze — nic nie ginie.
            text += $" Nie przeniesiono {report.Errors.Count} plików (np. z poprzedniej instalacji aplikacji) — " +
                    $"zostają w starych folderach. Pierwszy błąd: {report.Errors[0]}";
        }

        return text;
    }

    private async Task<PlaylistSnapshotResponse> WaitForSnapshotAsync(
        string url,
        int position,
        int count,
        string displayName,
        CancellationToken cancellationToken)
    {
        var waited = TimeSpan.Zero;
        while (true)
        {
            var poll = await _client.GetPlaylistSnapshotAsync(url, cancellationToken).ConfigureAwait(false);
            if (poll.Snapshot is { } snapshot)
            {
                return snapshot;
            }

            if (waited >= _options.SnapshotTimeout)
            {
                throw new TimeoutException(
                    $"PC nie odczytał składu playlisty w ciągu {_options.SnapshotTimeout.TotalMinutes:0} min.");
            }

            Report(position, count, displayName, $"PC odczytuje skład playlisty… ({waited.TotalSeconds:0} s)");
            var delay = poll.RetryAfter > TimeSpan.Zero ? poll.RetryAfter : PlaylistSnapshotPoll.DefaultRetryAfter;
            await _delay(delay, cancellationToken).ConfigureAwait(false);
            waited += delay;
        }
    }

    private async Task<(int Downloaded, int Failed)> DownloadNewTracksAsync(
        LibraryIndex index,
        PlaylistDiffResult diff,
        int position,
        int count,
        CancellationToken cancellationToken)
    {
        var downloaded = 0;
        var failed = 0;
        var chunkSize = Math.Clamp(_options.MaxTrackIdsPerJob, 1, 200);
        foreach (var chunk in diff.TracksToDownload.Chunk(chunkSize))
        {
            var wanted = chunk.ToDictionary(track => track.TrackId.Trim(), StringComparer.Ordinal);
            Report(position, count, diff.PlaylistName, $"PC pobiera {wanted.Count} nowych utworów…");
            var jobId = await _client.CreateJobAsync(
                new CreateJobRequest(diff.PlaylistUrl, _options.Engine, _options.AudioFormat, null, wanted.Keys.ToList()),
                cancellationToken).ConfigureAwait(false);

            var status = await WaitForJobAsync(jobId, diff.PlaylistName, position, count, cancellationToken).ConfigureAwait(false);
            var saved = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in status.Files)
            {
                // Pliki bez Spotify ID nie dadzą się przypisać do utworu playlisty (starszy serwer) — pomijamy je.
                if (file.TrackId is not { } trackId ||
                    !wanted.TryGetValue(trackId.Trim(), out var track) ||
                    saved.Contains(track.TrackId.Trim()))
                {
                    continue;
                }

                try
                {
                    Report(position, count, diff.PlaylistName, $"Przesyłam na telefon {saved.Count + 1}/{wanted.Count}: {track.Title}");
                    var storedName = await TransferAsync(jobId, file, cancellationToken).ConfigureAwait(false);
                    index.UpsertTrack(new LibraryTrackEntry(
                        track.TrackId.Trim(),
                        storedName,
                        track.Title,
                        track.Artists?.ToList() ?? [],
                        track.Album,
                        track.DurationSeconds,
                        file.SizeBytes,
                        file.Sha256,
                        _time.GetUtcNow()));
                    saved.Add(track.TrackId.Trim());
                    downloaded++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    System.Diagnostics.Debug.WriteLine($"Playlist update: {file.FileName}: {ex.Message}");
                }
            }

            failed += wanted.Count - saved.Count;
            if (saved.Count > 0)
            {
                await _store.SaveAsync(index, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                await _client.DeleteJobAsync(jobId, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Sprzątanie na PC jest pomocnicze; brakujące utwory i tak zlecimy ponownie przy następnej aktualizacji.
                System.Diagnostics.Debug.WriteLine($"Playlist update: DELETE job {jobId}: {ex.Message}");
            }
        }

        return (downloaded, failed);
    }

    private async Task<JobStatusResponse> WaitForJobAsync(
        Guid jobId,
        string playlistName,
        int position,
        int count,
        CancellationToken cancellationToken)
    {
        var waited = TimeSpan.Zero;
        while (true)
        {
            var status = await _client.GetJobStatusAsync(jobId, cancellationToken).ConfigureAwait(false);
            if (status.Status is JobStatus.Completed or JobStatus.PartiallyCompleted or JobStatus.Failed)
            {
                return status;
            }

            if (waited >= _options.JobTimeout)
            {
                throw new TimeoutException($"PC nie skończył pobierania nowych utworów w ciągu {_options.JobTimeout.TotalMinutes:0} min.");
            }

            var progress = status.TotalFiles > 0 ? $" {status.ReadyFiles}/{status.TotalFiles}" : string.Empty;
            Report(position, count, playlistName, $"PC pobiera nowe utwory{progress}…");
            await _delay(_options.JobPollInterval, cancellationToken).ConfigureAwait(false);
            waited += _options.JobPollInterval;
        }
    }

    private async Task<string> TransferAsync(Guid jobId, TrackFileDto file, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_options.TempDirectory);
        var tempPath = Path.Combine(_options.TempDirectory, $"{jobId:N}-{Guid.NewGuid():N}.part");
        try
        {
            await using var temp = new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            var maxAttempts = Math.Max(1, _options.DownloadRetry.MaxAttempts);
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await _client.DownloadFileAsync(jobId, file.FileName, temp, file.Sha256, null, cancellationToken)
                        .ConfigureAwait(false);
                    break;
                }
                catch (Exception ex) when (RetryPolicy.IsTransient(ex) && attempt < maxAttempts && !cancellationToken.IsCancellationRequested)
                {
                    // Zerwane połączenie: część pliku zostaje w temp, a kolejna próba wznawia od jej długości (Range
                    // w DownloadFileAsync). Niezgodna suma SHA-256 znaczy, że te bajty są złe — wtedy zaczynamy od zera.
                    // Po ostatniej nieudanej próbie plik tymczasowy kasuje finally poniżej.
                    if (ex is SyncApiException { Kind: SyncApiErrorKind.ChecksumMismatch })
                    {
                        temp.SetLength(0);
                    }

                    await _delay(_options.DownloadRetry.GetDelay(attempt), cancellationToken).ConfigureAwait(false);
                }
            }

            temp.Seek(0, SeekOrigin.Begin);
            return await _library.SaveTrackAsync(temp, file.FileName, GetMimeType(file.FileName), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            try
            {
                File.Delete(tempPath);
            }
            catch (IOException)
            {
            }
        }
    }

    private async Task TryDeleteOldPlaylistFileAsync(string fileName, CancellationToken cancellationToken)
    {
        try
        {
            await _playlistFiles.DeleteAsync(fileName, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Stary plik po zmianie nazwy to kosmetyka; nowy już jest zapisany.
            System.Diagnostics.Debug.WriteLine($"Playlist update: delete {fileName}: {ex.Message}");
        }
    }

    /// <summary>Czy link prowadzi do playlisty Spotify (album i utwór idą zwykłym zadaniem do folderu).</summary>
    public static bool IsPlaylistUrl(string? url)
    {
        // Tylko https, tak jak serwer PC (PlaylistSnapshotParser) — inny link poszedłby do odczytu składu i dostał 400.
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(uri.Host, "open.spotify.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var start = segments.Length > 0 && segments[0].StartsWith("intl-", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        return segments.Length >= start + 2 &&
               string.Equals(segments[start], "playlist", StringComparison.OrdinalIgnoreCase) &&
               segments[start + 1].Length > 0;
    }

    private static string GetMimeType(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".mp3" => "audio/mpeg",
            ".m4a" => "audio/mp4",
            ".opus" => "audio/ogg",
            ".ogg" => "audio/ogg",
            ".flac" => "audio/flac",
            ".wav" => "audio/wav",
            _ => "audio/mpeg"
        };

    internal static string Summarize(IReadOnlyList<PlaylistUpdateResult> results)
    {
        var failed = results.Count(r => r.Outcome == PlaylistUpdateOutcome.Failed);
        var downloaded = results.Sum(r => r.DownloadedCount);
        var removed = results.Where(r => r.Outcome != PlaylistUpdateOutcome.Failed).Sum(r => r.RemovedCount);
        var text = $"Zaktualizowano {results.Count - failed}/{results.Count} playlist: nowych plików {downloaded}, usuniętych z playlist {removed}.";
        if (failed > 0)
        {
            var first = results.First(r => r.Outcome == PlaylistUpdateOutcome.Failed);
            text += $" Błąd: {first.Name} — {first.Error}";
        }

        return text;
    }

    private void Publish(LibraryIndex index)
    {
        lock (_stateLock)
        {
            _playlists = index.Playlists.ToList();
            _unassignedTrackCount = index.GetUnassignedTracks().Count;
        }

        OnChanged();
    }

    private void Report(int position, int count, string playlistName, string message)
    {
        var text = count > 1 ? $"{position + 1}/{count} {playlistName}: {message}" : $"{playlistName}: {message}";
        SetStatus(text);
        TryForeground(new SyncNotificationState(NotificationTitle, text, position, count, IsIndeterminate: count <= 1));
    }

    private void SetStatus(string message)
    {
        lock (_stateLock)
        {
            _statusMessage = message;
        }

        OnChanged();
    }

    private void TryForeground(SyncNotificationState? state)
    {
        try
        {
            if (state is null)
            {
                _foreground.Stop();
            }
            else
            {
                _foreground.StartOrUpdate(state);
            }
        }
        catch (Exception ex)
        {
            // Powiadomienie jest pomocnicze; jego błąd nie może przerwać aktualizacji.
            System.Diagnostics.Debug.WriteLine($"Playlist update foreground: {ex.Message}");
        }
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// Jedna usługa pierwszego planu dzielona przez dwóch właścicieli (zadania z <see cref="SyncOrchestrator"/>
/// i aktualizację playlist): powiadomienie znika dopiero, gdy obaj skończą, a gdy jeden kończy,
/// wraca stan drugiego.
/// </summary>
public sealed class SharedSyncForegroundService
{
    private readonly ISyncForegroundService _inner;
    private readonly Lock _gate = new();
    private readonly SyncNotificationState?[] _states = new SyncNotificationState?[2];

    public SharedSyncForegroundService(ISyncForegroundService inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        Jobs = new Owner(this, 0);
        Playlists = new Owner(this, 1);
    }

    /// <summary>Widok dla <see cref="SyncOrchestrator"/>.</summary>
    public ISyncForegroundService Jobs { get; }

    /// <summary>Widok dla <see cref="PlaylistUpdateService"/>.</summary>
    public ISyncForegroundService Playlists { get; }

    private void Set(int owner, SyncNotificationState? state)
    {
        lock (_gate)
        {
            var wasActive = _states[owner] is not null;
            _states[owner] = state;
            if (state is not null)
            {
                _inner.StartOrUpdate(state);
                return;
            }

            if (!wasActive)
            {
                return;
            }

            var other = _states[1 - owner];
            if (other is null)
            {
                _inner.Stop();
            }
            else
            {
                _inner.StartOrUpdate(other);
            }
        }
    }

    private sealed class Owner(SharedSyncForegroundService shared, int slot) : ISyncForegroundService
    {
        public void StartOrUpdate(SyncNotificationState state) =>
            shared.Set(slot, state ?? throw new ArgumentNullException(nameof(state)));

        public void Stop() => shared.Set(slot, null);
    }
}
