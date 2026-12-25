using System.Collections.Concurrent;
using System.Text;
using MusicSync.AndroidApp.Services;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Tests.Update;

/// <summary>Udawany serwer PC dla aktualizacji playlist: składy playlist, zadania z trackIds i pliki z TrackId.</summary>
internal sealed class FakePlaylistServer : ISyncApiClient
{
    private readonly ConcurrentDictionary<string, PlaylistSnapshotResponse> _playlists = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _snapshotErrors = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _pendingPolls = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, (List<TrackFileDto> Files, int Requested, int StatusCalls)> _jobs = new();

    public List<string> SnapshotRequests { get; } = [];
    public List<CreateJobRequest> CreatedJobs { get; } = [];
    public List<Guid> DeletedJobs { get; } = [];
    public HashSet<string> UndeliverableTrackIds { get; } = new(StringComparer.Ordinal);
    public bool AddFileWithoutTrackId { get; set; }

    /// <summary>Errors thrown by the next snapshot, status and create requests, one per request.</summary>
    public Queue<Exception> SnapshotFaults { get; } = new();

    public Queue<Exception> StatusFaults { get; } = new();

    public Queue<Exception> CreateFaults { get; } = new();

    public Exception? DeleteFault { get; set; }

    public int StatusRequests { get; private set; }

    /// <summary>File names asked for, in order.</summary>
    public List<string> Downloads { get; } = [];

    public static SyncApiException Fault(SyncApiErrorKind kind, System.Net.HttpStatusCode? status = null) =>
        new(kind, "fault " + kind, status);

    /// <summary>Gdy ustawione, zlecenie zadania czeka na ten sygnał (test sprawdza stan „w toku”).</summary>
    public TaskCompletionSource? HoldJobs { get; set; }

    public static string Url(char c) => "https://open.spotify.com/playlist/" + new string(c, 22);

    public static string Id(string seed) => (seed + new string('x', 22))[..22];

    public static PlaylistTrackDto Track(string seed, string? title = null) =>
        new(Id(seed), title ?? $"Song {seed}", ["Artist " + seed], "Album", 200);

    public void SetPlaylist(string url, string name, params PlaylistTrackDto[] tracks)
    {
        _snapshotErrors.TryRemove(url, out _);
        _playlists[url] = new PlaylistSnapshotResponse(url, name, tracks.ToList());
    }

    public void FailSnapshot(string url, string reason) => _snapshotErrors[url] = reason;

    public void SetPendingPolls(string url, int count) => _pendingPolls[url] = count;

    public void Configure(string baseUrl, string apiKey)
    {
    }

    public Task<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new HealthResponse("1.0.0", true, SpotifyDirectAvailable));

    public bool SpotifyDirectAvailable { get; set; }

    public Task<PlaylistSnapshotPoll> GetPlaylistSnapshotAsync(string playlistUrl, CancellationToken cancellationToken = default)
    {
        lock (SnapshotRequests)
        {
            SnapshotRequests.Add(playlistUrl);
        }

        if (SnapshotFaults.TryDequeue(out var fault))
        {
            return Task.FromException<PlaylistSnapshotPoll>(fault);
        }

        if (_snapshotErrors.TryGetValue(playlistUrl, out var reason))
        {
            return Task.FromException<PlaylistSnapshotPoll>(
                new SyncApiException(SyncApiErrorKind.ServerError, reason, System.Net.HttpStatusCode.BadGateway));
        }

        if (_pendingPolls.TryGetValue(playlistUrl, out var pending) && pending > 0)
        {
            _pendingPolls[playlistUrl] = pending - 1;
            return Task.FromResult(PlaylistSnapshotPoll.Pending(TimeSpan.FromSeconds(7)));
        }

        return _playlists.TryGetValue(playlistUrl, out var snapshot)
            ? Task.FromResult(PlaylistSnapshotPoll.Ready(snapshot))
            : Task.FromException<PlaylistSnapshotPoll>(new SyncApiException(SyncApiErrorKind.ServerError, "unknown playlist"));
    }

    public async Task<Guid> CreateJobAsync(CreateJobRequest request, CancellationToken cancellationToken = default)
    {
        if (HoldJobs is { } hold)
        {
            await hold.Task.WaitAsync(cancellationToken);
        }

        lock (CreatedJobs)
        {
            CreatedJobs.Add(request);
        }

        if (CreateFaults.TryDequeue(out var fault))
        {
            throw fault;
        }

        var snapshot = _playlists[request.Url];
        var files = new List<TrackFileDto>();
        foreach (var id in request.TrackIds ?? [])
        {
            if (UndeliverableTrackIds.Contains(id))
            {
                continue;
            }

            var track = snapshot.Tracks.First(t => t.TrackId == id);
            var fileName = $"{track.Artists[0]} - {track.Title}.mp3";
            files.Add(new TrackFileDto(fileName, Encoding.UTF8.GetByteCount(Content(fileName)), "sha-" + id, id));
        }

        if (AddFileWithoutTrackId)
        {
            files.Add(new TrackFileDto("Unknown - Stray.mp3", 5, "sha-stray"));
        }

        var jobId = Guid.NewGuid();
        _jobs[jobId] = (files, request.TrackIds?.Count ?? 0, 0);
        return jobId;
    }

    public Task<JobStatusResponse> GetJobStatusAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        StatusRequests++;
        if (StatusFaults.TryDequeue(out var fault))
        {
            return Task.FromException<JobStatusResponse>(fault);
        }

        var job = _jobs[jobId];
        _jobs[jobId] = job with { StatusCalls = job.StatusCalls + 1 };
        if (job.StatusCalls == 0)
        {
            return Task.FromResult(new JobStatusResponse(jobId, JobStatus.Running, job.Requested, 0, "downloading", []));
        }

        var status = job.Files.Count(f => f.TrackId is not null) == job.Requested ? JobStatus.Completed : JobStatus.PartiallyCompleted;
        return Task.FromResult(new JobStatusResponse(jobId, status, job.Requested, job.Files.Count, "done", job.Files));
    }

    public Task DeleteJobAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        lock (DeletedJobs)
        {
            DeletedJobs.Add(jobId);
        }

        return DeleteFault is { } fault ? Task.FromException(fault) : Task.CompletedTask;
    }

    public Task<string> UpdateToolsAsync(CancellationToken cancellationToken = default) => Task.FromResult("OK");

    public async Task<string> DownloadFileAsync(Guid jobId, string fileName, Stream destination, string? expectedSha256 = null,
        IProgress<long>? bytesDownloadedProgress = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Downloads.Add(fileName);
        var bytes = Encoding.UTF8.GetBytes(Content(fileName));
        await destination.WriteAsync(bytes, cancellationToken);
        return expectedSha256 ?? string.Empty;
    }

    public static string Content(string fileName) => "audio:" + fileName;
}

/// <summary>Udawana biblioteka All: zapamiętuje zapisane pliki; nazwa „po oczyszczeniu” ma zamienione ':' na '-'.</summary>
internal sealed class RecordingTrackLibrary : IPlaylistTrackLibrary
{
    public ConcurrentDictionary<string, string> Files { get; } = new(StringComparer.Ordinal);
    public HashSet<string> FailingFileNames { get; } = new(StringComparer.Ordinal);

    /// <summary>Called after a file is in the library, before the update hears about it.</summary>
    public Action? AfterSave { get; set; }

    public async Task<string> SaveTrackAsync(Stream content, string fileName, string mimeType, CancellationToken cancellationToken = default)
    {
        if (FailingFileNames.Contains(fileName))
        {
            throw new IOException("MediaStore insert failed");
        }

        using var reader = new StreamReader(content, Encoding.UTF8);
        var text = await reader.ReadToEndAsync(cancellationToken);
        var stored = fileName.Replace(':', '-');
        Files[stored] = text;
        AfterSave?.Invoke();
        return stored;
    }

    /// <summary>False = like Android without the audio permission: the library cannot tell which files are gone.</summary>
    public bool CanSeeAllFiles { get; set; } = true;

    public Exception? FindMissingError { get; set; }

    /// <summary>Files put into All by something else, e.g. moved there by the migration.</summary>
    public Func<IEnumerable<string>> OtherFiles { get; set; } = () => [];

    public int FindMissingCalls { get; private set; }

    public Task<IReadOnlyCollection<string>?> FindMissingAsync(IReadOnlyCollection<string> fileNames, CancellationToken cancellationToken = default)
    {
        FindMissingCalls++;
        if (FindMissingError is { } error)
        {
            return Task.FromException<IReadOnlyCollection<string>?>(error);
        }

        return Task.FromResult<IReadOnlyCollection<string>?>(
            CanSeeAllFiles ? fileNames.Except(Files.Keys.Concat(OtherFiles()), StringComparer.OrdinalIgnoreCase).ToList() : null);
    }

    /// <summary>Track files that, like files of an earlier installation, the user did not allow deleting.</summary>
    public HashSet<string> UndeletableFileNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> DeleteRequests { get; } = [];

    public Task<IReadOnlyCollection<string>> DeleteTracksAsync(IReadOnlyCollection<string> fileNames, CancellationToken cancellationToken = default)
    {
        var gone = new List<string>();
        foreach (var fileName in fileNames)
        {
            DeleteRequests.Add(fileName);
            if (UndeletableFileNames.Contains(fileName))
            {
                continue;
            }

            Files.TryRemove(fileName, out _);
            gone.Add(fileName);
        }

        return Task.FromResult<IReadOnlyCollection<string>>(gone);
    }
}

/// <summary>Udawane pliki .m3u8 w Music/MusicSync.</summary>
internal sealed class RecordingPlaylistFiles : IPlaylistFileStore
{
    public ConcurrentDictionary<string, string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Writes { get; } = [];
    public List<string> Deletes { get; } = [];
    public HashSet<string> FailingFileNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Nazwy zajęte przez pliki innej instalacji: zapis pod taką nazwą dostaje (jak w MediaStore) „ (1)”.
    /// Zapis pod nazwą, którą już mamy w <see cref="Files"/>, nadpisuje własny plik.
    /// </summary>
    public HashSet<string> ForeignFileNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task<string> WriteAsync(string fileName, string content, CancellationToken cancellationToken = default)
    {
        if (FailingFileNames.Contains(fileName))
        {
            return Task.FromException<string>(new IOException("cannot write " + fileName));
        }

        lock (Writes)
        {
            Writes.Add(fileName);
        }

        var stored = fileName;
        if (ForeignFileNames.Contains(fileName) && !Files.ContainsKey(fileName))
        {
            stored = Path.GetFileNameWithoutExtension(fileName) + " (1)" + Path.GetExtension(fileName);
        }

        Files[stored] = content;
        return Task.FromResult(stored);
    }

    /// <summary>Playlist files whose deletion fails (MediaStore error).</summary>
    public HashSet<string> FailingDeletes { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task DeleteAsync(string fileName, CancellationToken cancellationToken = default)
    {
        if (FailingDeletes.Contains(fileName))
        {
            return Task.FromException(new IOException("cannot delete " + fileName));
        }

        lock (Deletes)
        {
            Deletes.Add(fileName);
        }

        Files.TryRemove(fileName, out _);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Udawany MediaStore dla migracji starych folderów: wiersze audio w <c>Music/MusicSync/…</c>, przeniesienie zmienia
/// folder na All, pliki .m3u8 trafiają do tego samego <see cref="RecordingPlaylistFiles"/> co pliki aktualizacji.
/// </summary>
internal sealed class FakeMigrationMediaStore(RecordingPlaylistFiles playlistFiles) : ILibraryMigrationMediaStore
{
    private long _nextId = 1;

    public List<MediaStoreAudioRow> Rows { get; } = [];

    /// <summary>Nazwy plików z poprzedniej instalacji aplikacji: przeniesienie kończy się brakiem uprawnień.</summary>
    public HashSet<string> ForeignFileNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int QueryCount { get; private set; }

    public void AddLegacyFile(string folder, string fileName, long size = 100) =>
        Rows.Add(new MediaStoreAudioRow(_nextId++, $"Music/MusicSync/{folder}/", fileName, size));

    public IEnumerable<string> FilesIn(string folder) =>
        Rows.Where(r => r.RelativePath == $"Music/MusicSync/{folder}/").Select(r => r.FileName);

    public Task<IReadOnlyList<MediaStoreAudioRow>> QueryMusicSyncAudioAsync(CancellationToken cancellationToken = default)
    {
        QueryCount++;
        return Task.FromResult<IReadOnlyList<MediaStoreAudioRow>>(Rows.ToList());
    }

    public Task<string> MoveAudioToLibraryAsync(long mediaStoreId, string targetFileName, CancellationToken cancellationToken = default)
    {
        var index = Rows.FindIndex(r => r.MediaStoreId == mediaStoreId);
        var row = Rows[index];
        if (ForeignFileNames.Contains(row.FileName))
        {
            return Task.FromException<string>(new UnauthorizedAccessException(
                $"Brak uprawnień zapisu do '{targetFileName}' (plik nie należy do bieżącej instalacji aplikacji)."));
        }

        Rows[index] = row with { RelativePath = "Music/MusicSync/All/", FileName = targetFileName };
        return Task.FromResult(targetFileName);
    }

    public Task<bool> DeleteAudioAsync(long mediaStoreId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Rows.RemoveAll(r => r.MediaStoreId == mediaStoreId) > 0);

    public Task<string> WritePlaylistAsync(string fileName, string content, CancellationToken cancellationToken = default) =>
        playlistFiles.WriteAsync(fileName, content, cancellationToken);
}

/// <summary>Zapamiętuje wywołania usługi pierwszego planu.</summary>
internal sealed class RecordingForeground : ISyncForegroundService
{
    public List<string> Calls { get; } = [];

    public void StartOrUpdate(SyncNotificationState state)
    {
        lock (Calls)
        {
            Calls.Add("start:" + state.Text);
        }
    }

    public void Stop()
    {
        lock (Calls)
        {
            Calls.Add("stop");
        }
    }
}
