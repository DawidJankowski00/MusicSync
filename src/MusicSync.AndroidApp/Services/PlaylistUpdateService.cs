using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Media;
using MusicSync.AndroidApp.Resources.Strings;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Services;

/// <summary>Shared track library <c>Music/MusicSync/All</c> (MediaStore on Android).</summary>
public interface IPlaylistTrackLibrary
{
    /// <summary>
    /// Saves a track into the library and returns the actual stored filename (after sanitization and
    /// deduplication) — this name goes into the library index and <c>.m3u8</c> playlists.
    /// </summary>
    Task<string> SaveTrackAsync(Stream content, string fileName, string mimeType, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes track files from the library and returns the names that are gone afterwards (a file that was
    /// already missing counts as gone). Files Android does not let the app delete are left out of the result.
    /// </summary>
    Task<IReadOnlyCollection<string>> DeleteTracksAsync(IReadOnlyCollection<string> fileNames, CancellationToken cancellationToken = default);

    /// <summary>
    /// Which of the given files are gone from the library (e.g. deleted in a file manager). Null when the library
    /// cannot tell for sure, for example without the permission to see files of an earlier installation.
    /// </summary>
    Task<IReadOnlyCollection<string>?> FindMissingAsync(IReadOnlyCollection<string> fileNames, CancellationToken cancellationToken = default);
}

/// <summary>Playlist <c>.m3u8</c> files in <c>Music/MusicSync</c> (MediaStore on Android).</summary>
public interface IPlaylistFileStore
{
    /// <summary>
    /// Creates or overwrites a playlist file and returns the actual stored filename (MediaStore may append
    /// " (1)" when a file with that name belongs to a prior app installation); this name is stored in the index.
    /// </summary>
    Task<string> WriteAsync(string fileName, string content, CancellationToken cancellationToken = default);

    /// <summary>Deletes this app's playlist file (e.g. after playlist rename); missing file is not an error.</summary>
    Task DeleteAsync(string fileName, CancellationToken cancellationToken = default);
}

public enum PlaylistUpdateOutcome
{
    /// <summary>Track list unchanged; .m3u8 file left untouched.</summary>
    Unchanged,

    /// <summary>New tracks downloaded and/or .m3u8 file rewritten.</summary>
    Updated,

    /// <summary>.m3u8 file rewritten, but some new tracks failed to download (retried next update).</summary>
    PartiallyUpdated,

    /// <summary>Playlist update failed (e.g. PC could not read track list); remaining playlists proceed.</summary>
    Failed
}

/// <summary>Result of updating a single playlist.</summary>
public sealed record PlaylistUpdateResult(
    string Url,
    string Name,
    PlaylistUpdateOutcome Outcome,
    int AddedCount = 0,
    int RemovedCount = 0,
    int DownloadedCount = 0,
    int FailedDownloads = 0,
    string? Error = null);

/// <summary>Options for playlist update execution.</summary>
public sealed class PlaylistUpdateOptions
{
    /// <summary>Temporary directory for downloading from PC before saving to MediaStore.</summary>
    public string TempDirectory { get; init; } = Path.Combine(Path.GetTempPath(), "musicsync-playlist-update");

    /// <summary>How long to wait for PC to read the playlist snapshot (spotDL takes 40 s to a few minutes).</summary>
    public TimeSpan SnapshotTimeout { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>Polling interval for the new-tracks download job.</summary>
    public TimeSpan JobPollInterval { get; init; } = TimeSpan.FromSeconds(2.5);

    /// <summary>Maximum time to wait for a single download job.</summary>
    public TimeSpan JobTimeout { get; init; } = TimeSpan.FromHours(3);

    /// <summary>Retry policy when downloading tracks from PC (same as <see cref="SyncOrchestrator"/>).</summary>
    public RetryPolicy DownloadRetry { get; init; } = new();

    /// <summary>
    /// How long one connection loss may last while waiting for the PC (snapshot or job) before the playlist fails.
    /// Counted again after every answer.
    /// </summary>
    public TimeSpan ReconnectTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The same limit while the PC has not answered in this run yet, or after a connection loss that used up
    /// <see cref="ReconnectTimeout"/>: with the PC off, each further playlist must fail soon.
    /// </summary>
    public TimeSpan FirstContactTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long deleting a job on the PC may take; the deletion is best-effort.</summary>
    public TimeSpan DeleteJobTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public DownloadEngine Engine { get; init; } = DownloadEngine.SpotDl;

    public string AudioFormat { get; init; } = "mp3";

    /// <summary>Maximum track IDs per job (server accepts at most 200).</summary>
    public int MaxTrackIdsPerJob { get; init; } = 200;
}

/// <summary>
/// Live playlist updates: for each indexed (or newly shared) playlist, fetches its track list
/// from PC, computes the diff (<see cref="PlaylistDiff"/>), downloads only missing tracks (by Spotify ID)
/// into <c>Music/MusicSync/All</c>, rewrites the <c>.m3u8</c> file, and saves the library index.
/// Removed tracks remain in All (Q4: no file deletion and no "Other" playlist).
/// A failure on one playlist does not stop the others. No MAUI dependency — tested on net10.0.
/// </summary>
public sealed class PlaylistUpdateService
{
    private static string NotificationTitle => Sync.PlaylistUpdateNotificationTitle;

    private readonly ISyncApiClient _client;
    private readonly ILibraryIndexStore _store;
    private readonly IPlaylistTrackLibrary _library;
    private readonly IPlaylistFileStore _playlistFiles;
    private readonly PlaylistUpdateOptions _options;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly ISyncForegroundService _foreground;
    private readonly TimeProvider _time;
    private readonly ILibraryMigrationMediaStore? _legacyMigration;
    private readonly IPlaylistJobStore _jobStore;
    private readonly SemaphoreSlim _runGate = new(1, 1);
    private readonly Lock _stateLock = new();

    private IReadOnlyList<SyncedPlaylistEntry> _playlists = [];
    private IReadOnlyList<PlaylistUpdateResult> _lastResults = [];
    private int _unassignedTrackCount;
    private int _runningCount;
    private string _statusMessage = string.Empty;
    private bool _migrationAttempted;

    // Whether the PC answered in this run (runs are serialized by _runGate); see PlaylistUpdateOptions.FirstContactTimeout.
    private bool _pcReached;

    // The index of the current run (runs are serialized by _runGate); says which file names belong to other tracks.
    private LibraryIndex _runIndex = new();

    public PlaylistUpdateService(
        ISyncApiClient client,
        ILibraryIndexStore store,
        IPlaylistTrackLibrary library,
        IPlaylistFileStore playlistFiles,
        PlaylistUpdateOptions? options = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        ISyncForegroundService? foregroundService = null,
        TimeProvider? timeProvider = null,
        ILibraryMigrationMediaStore? legacyMigration = null,
        IPlaylistJobStore? jobStore = null)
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
        _jobStore = jobStore ?? new PlaylistJobStore();
    }

    /// <summary>State changed (playlist list, status message, running state); raised from background threads.</summary>
    public event EventHandler? Changed;

    /// <summary>Synced playlists from the most recently loaded index.</summary>
    public IReadOnlyList<SyncedPlaylistEntry> Playlists
    {
        get { lock (_stateLock) { return _playlists; } }
    }

    /// <summary>Results of the latest update run (one per playlist).</summary>
    public IReadOnlyList<PlaylistUpdateResult> LastResults
    {
        get { lock (_stateLock) { return _lastResults; } }
    }

    /// <summary>Tracks in All no longer belonging to any playlist (kept in library per Q4).</summary>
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

    /// <summary>Whether legacy playlist folders still need migration into All during this app session.</summary>
    public bool NeedsMigration
    {
        get { lock (_stateLock) { return _legacyMigration is not null && !_migrationAttempted; } }
    }

    /// <summary>
    /// On startup: migrates legacy playlist folders (<c>Music/MusicSync/&lt;folder&gt;</c>) to All
    /// and writes <c>.m3u8</c> files for them (<see cref="LibraryMigrationRunner"/>). Serialized through
    /// the same queue as updates because both mutate the library index. Runs once per app launch.
    /// </summary>
    public async Task MigrateLegacyFoldersAsync(CancellationToken cancellationToken = default)
    {
        if (!NeedsMigration)
        {
            return;
        }

        await RunAsync(newPlaylistUrl: null, cancellationToken, migrationOnly: true).ConfigureAwait(false);
    }

    /// <summary>
    /// After an album or track job: moves the files of <paramref name="folder"/> (in <c>Music/MusicSync</c>) into the library,
    /// so the player shows them without an app restart. Waits in the same queue as updates.
    /// </summary>
    public async Task ImportJobFolderAsync(string? folder, CancellationToken cancellationToken = default)
    {
        if (_legacyMigration is not null)
        {
            await RunAsync(null, cancellationToken, migrationOnly: true, jobFolder: MediaStoreNames.SanitizeFolderName(folder))
                .ConfigureAwait(false);
        }
    }

    /// <summary>Loads the index so the playlist list displays without connecting to PC.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var index = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
            Publish(index);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SetStatus(Text.Format(Sync.PlaylistsIndexLoadFailed, ex.Message));
        }
    }

    /// <summary>Updates all indexed playlists ("Update playlists" button).</summary>
    public Task<IReadOnlyList<PlaylistUpdateResult>> UpdateAllAsync(CancellationToken cancellationToken = default) =>
        RunAsync(newPlaylistUrl: null, cancellationToken);

    /// <summary>
    /// Newly shared playlist: adds it to the index, downloads its tracks to All, and creates the
    /// <c>.m3u8</c> file named after the playlist. If already indexed, simply updates it.
    /// </summary>
    public async Task<PlaylistUpdateResult> AddPlaylistAsync(string playlistUrl, CancellationToken cancellationToken = default)
    {
        var normalized = LibraryIndex.NormalizePlaylistUrl(playlistUrl);
        if (string.IsNullOrEmpty(normalized))
        {
            throw new ArgumentException("Provide a Spotify playlist URL.", nameof(playlistUrl));
        }

        var results = await RunAsync(normalized, cancellationToken).ConfigureAwait(false);
        return results.Count > 0
            ? results[0]
            : new PlaylistUpdateResult(normalized, normalized, PlaylistUpdateOutcome.Failed, Error: StatusMessage);
    }

    /// <summary>What deleting the playlist would delete (for the confirmation dialog); null when it is not indexed.</summary>
    public async Task<PlaylistDeletionPlan?> PreviewDeletionAsync(
        string playlistUrl,
        IReadOnlyCollection<string>? playingTrackIds = null,
        CancellationToken cancellationToken = default)
    {
        var index = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
        return PlaylistDeletion.Plan(index, playlistUrl, deleteTracks: true, playingTrackIds);
    }

    /// <summary>
    /// The "Delete" action: asks the user with the plan (null = cancel, false = keep tracks, true = also delete the
    /// tracks in no other playlist) and deletes. Returns null when the user cancelled.
    /// </summary>
    public async Task<PlaylistDeletionResult?> DeleteWithConfirmationAsync(
        string playlistUrl,
        Func<PlaylistDeletionPlan, Task<bool?>> askDeleteTracks,
        IReadOnlyCollection<string>? playingTrackIds = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(askDeleteTracks);
        var plan = await PreviewDeletionAsync(playlistUrl, playingTrackIds, cancellationToken).ConfigureAwait(false);
        if (plan is null)
        {
            var missing = new PlaylistDeletionResult(PlaylistDeletionOutcome.NotFound, playlistUrl ?? string.Empty);
            SetStatus(PlaylistDeletion.Describe(missing));
            return missing;
        }

        var choice = await askDeleteTracks(plan).ConfigureAwait(false);
        return choice is { } deleteTracks
            ? await DeletePlaylistAsync(playlistUrl!, deleteTracks, playingTrackIds, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>
    /// Deletes a playlist: its <c>.m3u8</c> file and its index entry (so no manual or background update touches it
    /// again). With <paramref name="deleteTracks"/> also the tracks no other playlist uses and that are not in
    /// <paramref name="playingTrackIds"/>. Refused while a playlist update runs, so the two never write the index together.
    /// </summary>
    public async Task<PlaylistDeletionResult> DeletePlaylistAsync(
        string playlistUrl,
        bool deleteTracks,
        IReadOnlyCollection<string>? playingTrackIds = null,
        CancellationToken cancellationToken = default)
    {
        var fallbackName = playlistUrl ?? string.Empty;
        if (!await _runGate.WaitAsync(TimeSpan.Zero, cancellationToken).ConfigureAwait(false))
        {
            return Finish(new PlaylistDeletionResult(PlaylistDeletionOutcome.Busy, fallbackName));
        }

        try
        {
            LibraryIndex index;
            try
            {
                index = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Finish(new PlaylistDeletionResult(PlaylistDeletionOutcome.Failed, fallbackName, Error: ex.Message));
            }

            var plan = PlaylistDeletion.Plan(index, playlistUrl, deleteTracks, playingTrackIds);
            if (plan is null)
            {
                Publish(index);
                return Finish(new PlaylistDeletionResult(PlaylistDeletionOutcome.NotFound, fallbackName));
            }

            var name = string.IsNullOrWhiteSpace(plan.Playlist.Name) ? plan.Playlist.Url : plan.Playlist.Name;
            try
            {
                // The .m3u8 first: if it cannot be deleted the index still lists the playlist and the user can retry.
                if (!string.IsNullOrWhiteSpace(plan.Playlist.FileName))
                {
                    await _playlistFiles.DeleteAsync(plan.Playlist.FileName, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Finish(new PlaylistDeletionResult(PlaylistDeletionOutcome.Failed, name, Error: ex.Message));
            }

            var deletedCount = 0;
            var notDeleted = 0;
            if (plan.TracksToDelete.Count > 0)
            {
                IReadOnlyCollection<string> gone;
                try
                {
                    gone = await _library.DeleteTracksAsync(
                        plan.TracksToDelete.Select(t => t.FileName).ToList(),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    System.Diagnostics.Debug.WriteLine($"Playlist delete, tracks: {ex.Message}");
                    gone = [];
                }

                var goneNames = new HashSet<string>(gone, StringComparer.OrdinalIgnoreCase);
                foreach (var track in plan.TracksToDelete)
                {
                    if (goneNames.Contains(track.FileName))
                    {
                        index.RemoveTrack(track.TrackId);
                        deletedCount++;
                    }
                    else
                    {
                        notDeleted++;
                    }
                }
            }

            foreach (var track in plan.EntriesToForget ?? [])
            {
                index.RemoveTrack(track.TrackId);
            }

            index.RemovePlaylist(plan.Playlist.Url);
            try
            {
                await _store.SaveAsync(index, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Finish(new PlaylistDeletionResult(PlaylistDeletionOutcome.Failed, name, Error: ex.Message));
            }

            lock (_stateLock)
            {
                _lastResults = _lastResults
                    .Where(r => !string.Equals(
                        LibraryIndex.NormalizePlaylistUrl(r.Url),
                        LibraryIndex.NormalizePlaylistUrl(plan.Playlist.Url),
                        StringComparison.Ordinal))
                    .ToList();
            }

            Publish(index);
            return Finish(new PlaylistDeletionResult(
                PlaylistDeletionOutcome.Deleted,
                name,
                deletedCount,
                notDeleted,
                plan.KeptInOtherPlaylists,
                plan.KeptBecausePlaying));
        }
        finally
        {
            _runGate.Release();
        }

        PlaylistDeletionResult Finish(PlaylistDeletionResult result)
        {
            SetStatus(PlaylistDeletion.Describe(result));
            return result;
        }
    }

    private async Task<IReadOnlyList<PlaylistUpdateResult>> RunAsync(
        string? newPlaylistUrl,
        CancellationToken cancellationToken,
        bool migrationOnly = false,
        string? jobFolder = null)
    {
        lock (_stateLock)
        {
            _runningCount++;
        }

        OnChanged();
        var acquired = false;
        try
        {
            // Subsequent invocations (e.g. sharing another playlist during an update) wait in line.
            // Cancellation while queued must still decrement the active counter (in finally) so IsRunning clears.
            await _runGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;

            // Migrate before the first update so legacy tracks are indexed (otherwise we would re-download them).
            await MigrateIfNeededAsync(jobFolder, cancellationToken).ConfigureAwait(false);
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
                // Corrupt index is backed up by the store; do not update against an empty index
                // or we would re-download the entire library.
                SetStatus(Text.Format(Sync.LibraryIndexLoadFailed, ex.Message));
                return [];
            }

            _runIndex = index;
            Publish(index);
            // "legacy-folder:" entries (migrated folders) have no Spotify URL — PC would return 400.
            // They get linked when the user shares the playlist from Spotify (UpdateOneAsync).
            var legacyCount = index.Playlists.Count(p => LibraryMigrationPlan.IsLegacyPlaylistUrl(p.Url) && !p.IsFromJob);
            var urls = newPlaylistUrl is null
                ? index.Playlists
                    .Select(p => p.Url)
                    .Where(url => !LibraryMigrationPlan.IsLegacyPlaylistUrl(url) && !LibraryMigrationPlan.IsAlbumOrTrackUrl(url))
                    .ToList()
                : [newPlaylistUrl];
            if (urls.Count == 0)
            {
                SetStatus(legacyCount > 0
                    ? Text.Format(Sync.LegacyFoldersWithoutSpotifyUrl, legacyCount)
                    : Sync.NoSyncedPlaylists);
                return [];
            }

            // Once per run, not per playlist; a track downloaded in this run is taken off the set.
            var missingFiles = await FindMissingFilesAsync(index, cancellationToken).ConfigureAwait(false);
            _pcReached = false;
            var results = new List<PlaylistUpdateResult>(urls.Count);
            for (var i = 0; i < urls.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = await UpdateOneAsync(index, missingFiles, urls[i], i, urls.Count, cancellationToken).ConfigureAwait(false);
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

    /// <summary>
    /// Indexed files that are gone from the phone. When that is not certain (no permission, a MediaStore error) the
    /// set is empty: a wrong answer here would download the whole library again.
    /// </summary>
    private async Task<HashSet<string>> FindMissingFilesAsync(LibraryIndex index, CancellationToken cancellationToken)
    {
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (index.Tracks.Count == 0)
        {
            return missing;
        }

        try
        {
            var names = index.Tracks.Values.Select(track => track.FileName).ToList();
            missing.UnionWith(await _library.FindMissingAsync(names, cancellationToken).ConfigureAwait(false) ?? []);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine($"Playlist update: looking for missing files: {ex.Message}");
        }

        return missing;
    }

    private async Task<PlaylistUpdateResult> UpdateOneAsync(
        LibraryIndex index,
        HashSet<string> missingFiles,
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
            Report(position, count, displayName, Sync.ReadingPlaylistSnapshot);
            var snapshot = await WaitForSnapshotAsync(url, position, count, displayName, cancellationToken).ConfigureAwait(false);
            snapshot = CheckSnapshot(snapshot, previous);

            // Tracks moved from legacy folders have temporary "legacy:..." IDs; exact artist/title
            // matching upgrades them to Spotify IDs so diff does not re-download them.
            LegacyTrackMatcher.ReconcileWithSnapshot(index, snapshot);
            var diff = PlaylistDiff.Compute(index, snapshot, missingFiles);
            displayName = diff.PlaylistName.Length > 0 ? diff.PlaylistName : displayName;

            if (diff.TracksToDownload.Count > 0)
            {
                (downloaded, failedDownloads) = await DownloadNewTracksAsync(index, missingFiles, diff, position, count, cancellationToken)
                    .ConfigureAwait(false);
            }

            // Replace legacy folder entry ("legacy-folder:") with the Spotify playlist entry and its .m3u8.
            // Remove from index before choosing the filename so the new file can reuse the old name without a suffix.
            replacedLegacy = FindLegacyPlaylistToReplace(index, diff);
            if (replacedLegacy is not null)
            {
                index.RemovePlaylist(replacedLegacy.Url);
            }

            var previousFileName = previous is null
                ? null
                : previous.FileName ?? M3uWriter.BuildPlaylistFileName(previous.Name);
            // Keep the stored actual filename unless the Spotify playlist was renamed (MediaStore may have
            // assigned "Chill (1).m3u8" if "Chill.m3u8" came from an earlier app installation).
            var fileName = previous?.FileName is { Length: > 0 } storedName &&
                           string.Equals(previous.Name, diff.PlaylistName, StringComparison.Ordinal)
                ? storedName
                : previous is null &&
                  replacedLegacy?.FileName is { Length: > 0 } legacyStoredName &&
                  string.Equals(
                      MediaStoreNames.SanitizeFolderName(replacedLegacy.Name),
                      MediaStoreNames.SanitizeFolderName(diff.PlaylistName),
                      StringComparison.OrdinalIgnoreCase)
                    // Same folder and same name: overwrite the legacy playlist file (even with MediaStore suffix).
                    ? legacyStoredName
                    : M3uWriter.ResolvePlaylistFileName(index, diff.PlaylistUrl, diff.PlaylistName);
            var renamed = previousFileName is not null &&
                          !string.Equals(previousFileName, fileName, StringComparison.OrdinalIgnoreCase);

            // Rewrite .m3u8 whenever membership/order/name changed or missing files were downloaded; otherwise
            // keep it untouched so players do not re-scan unnecessarily.
            var rewrite = diff.PlaylistFileChanged || downloaded > 0 || renamed || replacedLegacy is not null;
            if (rewrite)
            {
                Report(position, count, displayName, Sync.WritingPlaylistFile);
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
                failedDownloads > 0 ? Text.Format(Sync.PartialTrackDownloadWarning, failedDownloads) : null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (replacedLegacy is not null && index.FindPlaylistByUrl(replacedLegacy.Url) is null)
            {
                // New .m3u8 was not written — restore legacy folder entry for the next attempt.
                index.UpsertPlaylist(replacedLegacy);
            }

            // Tracks downloaded before the error are already saved in the index (one by one in TakeJobAsync),
            // so the next run will not re-download them.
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
    /// An empty track list never replaces a saved playlist: older servers send one also when spotDL could not read the
    /// tracks. An answer without a name keeps the saved name.
    /// </summary>
    private static PlaylistSnapshotResponse CheckSnapshot(PlaylistSnapshotResponse snapshot, SyncedPlaylistEntry? previous)
    {
        if (!snapshot.Tracks.Exists(track => !string.IsNullOrWhiteSpace(track?.TrackId)))
        {
            throw new InvalidOperationException(
                previous is { TrackIds.Count: > 0 } ? Sync.EmptySnapshotKept : Sync.EmptySnapshotNew);
        }

        if (!string.IsNullOrWhiteSpace(snapshot.Name))
        {
            return snapshot;
        }

        return snapshot with
        {
            Name = previous?.Name is { Length: > 0 } savedName ? savedName : MediaStoreNames.FallbackFolderName
        };
    }

    /// <summary>
    /// Finds the "legacy-folder:" entry matching this playlist: a folder named like the playlist,
    /// or one whose reconciled tracks are all present in the current snapshot. Other legacy folders stay untouched.
    /// </summary>
    internal static SyncedPlaylistEntry? FindLegacyPlaylistToReplace(LibraryIndex index, PlaylistDiffResult diff)
    {
        var wantedName = MediaStoreNames.SanitizeFolderName(diff.PlaylistName);
        var snapshotIds = new HashSet<string>(diff.OrderedTrackIds, StringComparer.Ordinal);
        SyncedPlaylistEntry? covered = null;
        foreach (var entry in index.Playlists)
        {
            // A folder the user named for an album or track is not an old copy of a playlist.
            if (!LibraryMigrationPlan.IsLegacyPlaylistUrl(entry.Url) || entry.IsFromJob)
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

    private async Task MigrateIfNeededAsync(string? jobFolder, CancellationToken cancellationToken)
    {
        bool onlyJob;
        lock (_stateLock)
        {
            onlyJob = _migrationAttempted;
            if (_legacyMigration is null || (onlyJob && jobFolder is null))
            {
                return;
            }
        }

        // The texts speak of old folders, so an import after a job reports only problems.
        if (!onlyJob)
        {
            SetStatus(Sync.MigratingLegacyFolders);
        }

        try
        {
            var report = await LibraryMigrationRunner.RunAsync(_legacyMigration, _store, _time, cancellationToken, jobFolder)
                .ConfigureAwait(false);
            if (!onlyJob || report.Errors.Count > 0)
            {
                SetStatus(DescribeMigration(report));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Migration failure must not block playlist updates; will retry on next app launch.
            SetStatus(Text.Format(Sync.LegacyMigrationFailed, ex.Message));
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

        var text = Text.Format(
            Sync.LegacyMigrationSummary,
            report.MovedCount,
            report.PlaylistsWritten,
            report.DeduplicatedCount);
        if (report.Errors.Count > 0)
        {
            // Common cause: the file belongs to a previous installation and Android restricts writes without createWriteRequest.
            // Those files remain in their original folder so nothing is lost.
            text += " " + Text.Format(Sync.LegacyMigrationErrorsNote, report.Errors.Count, report.Errors[0]);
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
            var poll = await AskWithReconnectAsync(
                token => _client.GetPlaylistSnapshotAsync(url, token),
                delay => waited += delay,
                position,
                count,
                displayName,
                cancellationToken).ConfigureAwait(false);
            if (poll.Snapshot is { } snapshot)
            {
                return snapshot;
            }

            if (waited >= _options.SnapshotTimeout)
            {
                throw new TimeoutException(Text.Format(Sync.SnapshotTimeout, _options.SnapshotTimeout.TotalMinutes.ToString("0", System.Globalization.CultureInfo.CurrentCulture)));
            }

            Report(position, count, displayName, Text.Format(Sync.ReadingPlaylistSnapshotElapsed, waited.TotalSeconds.ToString("0", System.Globalization.CultureInfo.CurrentCulture)));
            var delay = poll.RetryAfter > TimeSpan.Zero ? poll.RetryAfter : PlaylistSnapshotPoll.DefaultRetryAfter;
            await _delay(delay, cancellationToken).ConfigureAwait(false);
            waited += delay;
        }
    }

    private async Task<(int Downloaded, int Failed)> DownloadNewTracksAsync(
        LibraryIndex index,
        HashSet<string> missingFiles,
        PlaylistDiffResult diff,
        int position,
        int count,
        CancellationToken cancellationToken)
    {
        var downloaded = 0;
        var failed = 0;
        var toOrder = diff.TracksToDownload.ToList();

        // An earlier update was stopped (e.g. by Android's time limit) while its job ran on the PC: take that job first.
        if (_jobStore.Find(diff.PlaylistUrl) is { } pending)
        {
            var ordered = pending.TrackIds.ToHashSet(StringComparer.Ordinal);
            var wanted = toOrder.Where(track => ordered.Contains(track.TrackId.Trim())).ToList();
            if (await TakeJobAsync(pending.JobId, wanted, isContinued: true).ConfigureAwait(false))
            {
                toOrder.RemoveAll(wanted.Contains);
            }
        }

        var chunkSize = Math.Clamp(_options.MaxTrackIdsPerJob, 1, 200);
        foreach (var chunk in toOrder.Chunk(chunkSize))
        {
            var trackIds = chunk.Select(track => track.TrackId.Trim()).ToList();
            Report(position, count, diff.PlaylistName, Text.Format(Sync.DownloadingNewTracksCount, trackIds.Count));
            // Not repeated after an error: the PC may have accepted the job although its answer was lost,
            // and a second request would order the same tracks twice.
            var jobId = await _client.CreateJobAsync(
                new CreateJobRequest(diff.PlaylistUrl, _options.Engine, _options.AudioFormat, null, trackIds),
                cancellationToken).ConfigureAwait(false);
            _jobStore.Set(diff.PlaylistUrl, new PendingPlaylistJob(jobId, trackIds, _time.GetUtcNow()));
            await TakeJobAsync(jobId, chunk, isContinued: false).ConfigureAwait(false);
        }

        return (downloaded, failed);

        // Waits for the job and saves its tracks. False: the PC no longer knows the continued job, so order the tracks again.
        async Task<bool> TakeJobAsync(Guid jobId, IReadOnlyCollection<PlaylistTrackDto> tracks, bool isContinued)
        {
            var wanted = tracks.ToDictionary(track => track.TrackId.Trim(), StringComparer.Ordinal);
            var saved = 0;
            if (wanted.Count > 0)
            {
                try
                {
                    var status = await WaitForJobAsync(jobId, diff.PlaylistName, position, count, cancellationToken).ConfigureAwait(false);
                    saved = await TransferTracksAsync(jobId, status, wanted).ConfigureAwait(false);
                }
                catch (SyncApiException ex) when (ex.Kind == SyncApiErrorKind.NotFound)
                {
                    _jobStore.Set(diff.PlaylistUrl, null);
                    if (isContinued)
                    {
                        return false;
                    }

                    throw;
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // Giving up on this job: without this the PC would finish and keep files nobody takes. When the PC cannot
                    // be told, the next update continues the job. A cancelled update leaves it running for the next one too.
                    await DropJobAsync(jobId).ConfigureAwait(false);
                    throw;
                }
            }

            failed += wanted.Count - saved;
            await DropJobAsync(jobId, forgetAlways: true).ConfigureAwait(false);
            return true;
        }

        async Task DropJobAsync(Guid jobId, bool forgetAlways = false)
        {
            if (await TryDeleteJobAsync(jobId, cancellationToken).ConfigureAwait(false) || forgetAlways)
            {
                _jobStore.Set(diff.PlaylistUrl, null);
            }
        }

        async Task<int> TransferTracksAsync(Guid jobId, JobStatusResponse status, Dictionary<string, PlaylistTrackDto> wanted)
        {
            var saved = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in status.Files)
            {
                // Files without Spotify ID cannot be matched to playlist tracks (older server) — skip.
                if (file.TrackId is not { } trackId ||
                    !wanted.TryGetValue(trackId.Trim(), out var track) ||
                    saved.Contains(track.TrackId.Trim()))
                {
                    continue;
                }

                try
                {
                    Report(position, count, diff.PlaylistName, Text.Format(Sync.TransferringTrackProgress, saved.Count + 1, wanted.Count, track.Title));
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
                    // At once and also after a cancel: Android can end the app at any moment, and a file that is not in the
                    // index would be downloaded again.
                    await _store.SaveAsync(index, CancellationToken.None).ConfigureAwait(false);
                    missingFiles.Remove(storedName);
                    saved.Add(track.TrackId.Trim());
                    downloaded++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    System.Diagnostics.Debug.WriteLine($"Playlist update: {file.FileName}: {ex.Message}");
                }
            }

            return saved.Count;
        }
    }

    /// <summary>
    /// Asks the PC and, after a temporary error (no connection, 5xx), asks again with growing pauses until the
    /// connection loss lasts too long; then the last error escapes. Only for requests that change nothing on the PC.
    /// </summary>
    private async Task<T> AskWithReconnectAsync<T>(
        Func<CancellationToken, Task<T>> ask,
        Action<TimeSpan> onWaited,
        int position,
        int count,
        string displayName,
        CancellationToken cancellationToken)
    {
        // Both are counted: a request to an unreachable PC can itself take minutes.
        var lostSince = _time.GetTimestamp();
        var paused = TimeSpan.Zero;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var answer = await ask(cancellationToken).ConfigureAwait(false);
                _pcReached = true;
                return answer;
            }
            catch (Exception ex) when (IsTemporary(ex) && !cancellationToken.IsCancellationRequested)
            {
                var limit = _pcReached ? _options.ReconnectTimeout : _options.FirstContactTimeout;
                var delay = _options.DownloadRetry.GetDelay(attempt);
                if (paused + delay > limit || _time.GetElapsedTime(lostSince) > limit)
                {
                    _pcReached = false;
                    throw;
                }

                Report(position, count, displayName, Sync.ReconnectingToPc);
                await _delay(delay, cancellationToken).ConfigureAwait(false);
                paused += delay;
                onWaited(delay);
            }
        }
    }

    /// <summary>
    /// Errors that may pass by themselves. 502 is not one of them: with it the PC says why it could not read the
    /// playlist, and it repeats that answer for a while.
    /// </summary>
    private static bool IsTemporary(Exception exception) => exception is SyncApiException
    {
        Kind: SyncApiErrorKind.NetworkError
    } or SyncApiException
    {
        Kind: SyncApiErrorKind.ServerError,
        StatusCode: >= System.Net.HttpStatusCode.InternalServerError and not System.Net.HttpStatusCode.BadGateway
    };

    /// <summary>
    /// Deletes the job on the PC, best-effort: the PC also cleans up old jobs itself. True when the PC no longer has it.
    /// </summary>
    private async Task<bool> TryDeleteJobAsync(Guid jobId, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_options.DeleteJobTimeout);
        try
        {
            await _client.DeleteJobAsync(jobId, limit.Token).ConfigureAwait(false);
            return true;
        }
        catch (SyncApiException ex) when (ex.Kind == SyncApiErrorKind.NotFound)
        {
            return true;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine($"Playlist update: DELETE job {jobId}: {ex.Message}");
            return false;
        }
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
            var status = await AskWithReconnectAsync(
                token => _client.GetJobStatusAsync(jobId, token),
                delay => waited += delay,
                position,
                count,
                playlistName,
                cancellationToken).ConfigureAwait(false);
            if (status.Status is JobStatus.Completed or JobStatus.PartiallyCompleted or JobStatus.Failed)
            {
                return status;
            }

            if (waited >= _options.JobTimeout)
            {
                throw new TimeoutException(Text.Format(Sync.JobTimeout, _options.JobTimeout.TotalMinutes.ToString("0", System.Globalization.CultureInfo.CurrentCulture)));
            }

            var message = status.TotalFiles > 0
                ? Text.Format(Sync.DownloadingNewTracksProgress, status.ReadyFiles, status.TotalFiles)
                : Sync.DownloadingNewTracks;
            Report(position, count, playlistName, message);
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
                    // Dropped connection: keep partial temp file so next attempt resumes from its length (Range header in
                    // DownloadFileAsync). SHA-256 mismatch means existing bytes are bad, so restart from zero.
                    // After the final failed attempt the finally block below deletes the temp file.
                    if (ex is SyncApiException { Kind: SyncApiErrorKind.ChecksumMismatch })
                    {
                        temp.SetLength(0);
                    }

                    await _delay(_options.DownloadRetry.GetDelay(attempt), cancellationToken).ConfigureAwait(false);
                }
            }

            temp.Seek(0, SeekOrigin.Begin);
            var libraryName = PlaylistTrackFileName.Choose(_runIndex, file.TrackId, file.FileName);
            return await _library.SaveTrackAsync(temp, libraryName, GetMimeType(file.FileName), cancellationToken)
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
            // Deleting the old file after rename is cosmetic; the new playlist file is already saved.
            System.Diagnostics.Debug.WriteLine($"Playlist update: delete {fileName}: {ex.Message}");
        }
    }

    /// <summary>Whether the URL points to a Spotify playlist (albums and tracks use a regular folder job).</summary>
    public static bool IsPlaylistUrl(string? url)
    {
        // Require https like the PC server (PlaylistSnapshotParser); otherwise snapshot fetch would fail with 400.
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
        var text = Text.Format(Sync.UpdateSummary, results.Count - failed, results.Count, downloaded, removed);
        if (failed > 0)
        {
            var first = results.First(r => r.Outcome == PlaylistUpdateOutcome.Failed);
            text += " " + Text.Format(Sync.UpdateSummaryErrorSuffix, first.Name, first.Error);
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
            // Notifications are best-effort and must not abort playlist updates.
            System.Diagnostics.Debug.WriteLine($"Playlist update foreground: {ex.Message}");
        }
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// Single foreground service shared by two owners (<see cref="SyncOrchestrator"/> download jobs and
/// playlist updates): notification stays visible until both finish, restoring the other's state when one stops.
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

    /// <summary>Handle for <see cref="SyncOrchestrator"/>.</summary>
    public ISyncForegroundService Jobs { get; }

    /// <summary>Handle for <see cref="PlaylistUpdateService"/>.</summary>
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
