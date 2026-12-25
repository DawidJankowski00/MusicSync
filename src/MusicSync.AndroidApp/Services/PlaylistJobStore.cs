using System.Text.Json;

namespace MusicSync.AndroidApp.Services;

/// <summary>A download job of a playlist update that runs on the PC and whose tracks are not all on the phone yet.</summary>
public sealed record PendingPlaylistJob(Guid JobId, IReadOnlyList<string> TrackIds, DateTimeOffset CreatedAt);

/// <summary>
/// Remembers the unfinished job of each playlist, also across app restarts, so that an update stopped by Android
/// continues it instead of ordering the same tracks again.
/// </summary>
public interface IPlaylistJobStore
{
    PendingPlaylistJob? Find(string playlistUrl);

    /// <summary>Saves the job of a playlist, or forgets it when <paramref name="job"/> is null.</summary>
    void Set(string playlistUrl, PendingPlaylistJob? job);
}

/// <summary>
/// <see cref="IPlaylistJobStore"/> in a JSON file; without a path only in memory. A file that cannot be read or written
/// only means that the tracks are ordered again.
/// </summary>
public sealed class PlaylistJobStore(string? filePath = null, TimeProvider? timeProvider = null) : IPlaylistJobStore
{
    /// <summary>The PC deletes a finished job after a day, so an older entry is useless.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(3);

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private Dictionary<string, PendingPlaylistJob>? _jobs;

    public PendingPlaylistJob? Find(string playlistUrl)
    {
        lock (_gate)
        {
            return Load().TryGetValue(playlistUrl, out var job) && !IsOld(job) ? job : null;
        }
    }

    public void Set(string playlistUrl, PendingPlaylistJob? job)
    {
        lock (_gate)
        {
            var jobs = Load();
            foreach (var old in jobs.Where(pair => IsOld(pair.Value)).Select(pair => pair.Key).ToList())
            {
                jobs.Remove(old);
            }

            if (job is null)
            {
                jobs.Remove(playlistUrl);
            }
            else
            {
                jobs[playlistUrl] = job;
            }

            Save(jobs);
        }
    }

    private bool IsOld(PendingPlaylistJob job) => _time.GetUtcNow() - job.CreatedAt > MaxAge;

    private Dictionary<string, PendingPlaylistJob> Load()
    {
        if (_jobs is not null)
        {
            return _jobs;
        }

        try
        {
            if (filePath is not null && File.Exists(filePath))
            {
                _jobs = JsonSerializer.Deserialize<Dictionary<string, PendingPlaylistJob>>(File.ReadAllText(filePath))?
                    .Where(pair => pair.Value?.TrackIds is not null)
                    .ToDictionary(StringComparer.Ordinal);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Debug.WriteLine($"Playlist jobs: {ex.Message}");
        }

        return _jobs ??= new Dictionary<string, PendingPlaylistJob>(StringComparer.Ordinal);
    }

    private void Save(Dictionary<string, PendingPlaylistJob> jobs)
    {
        if (filePath is null)
        {
            return;
        }

        try
        {
            // A temporary file first, so that a killed app does not leave half of the file.
            var temporary = filePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(jobs));
            File.Move(temporary, filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Playlist jobs: {ex.Message}");
        }
    }
}
