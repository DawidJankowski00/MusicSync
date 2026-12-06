using System.Text.Json;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Services.Player;

/// <summary>
/// Trwały zapis kolejki odtwarzania i pozycji.
/// </summary>
public interface IPlaybackQueueStore
{
    /// <summary>Zapis albo <c>null</c>, gdy go nie ma lub jest uszkodzony.</summary>
    Task<PlaybackQueueSnapshot?> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(PlaybackQueueSnapshot snapshot, CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Kolejka w pliku JSON w katalogu aplikacji. Zapis atomowy (plik tymczasowy → zamiana), a uszkodzony plik
/// trafia do kopii <c>.bad-*</c> — aplikacja startuje wtedy z pustą kolejką zamiast się wywracać.
/// </summary>
public sealed class JsonPlaybackQueueStore : IPlaybackQueueStore
{
    private static readonly JsonSerializerOptions SerializerOptions = MusicSyncJson.CreateReadOnlyOptions();

    private readonly string _filePath;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JsonPlaybackQueueStore(string filePath, TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<PlaybackQueueSnapshot?> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_filePath))
            {
                return null;
            }

            PlaybackQueueSnapshot? snapshot;
            try
            {
                // Strumień zamknięty przed ewentualnym File.Move (wymagane na Windows w testach).
                await using (var stream = File.OpenRead(_filePath))
                {
                    snapshot = await JsonSerializer.DeserializeAsync<PlaybackQueueSnapshot>(stream, SerializerOptions, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (JsonException)
            {
                BackupCorruptedFile();
                return null;
            }

            if (snapshot is null || snapshot.Version != PlaybackQueueSnapshot.CurrentVersion)
            {
                return null;
            }

            return snapshot with
            {
                TrackIds = snapshot.TrackIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).ToList()
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(PlaybackQueueSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await JsonSerializer.SerializeAsync(stream, snapshot, SerializerOptions, cancellationToken)
                        .ConfigureAwait(false);
                }

                File.Move(tempPath, _filePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(_filePath))
            {
                File.Delete(_filePath);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void BackupCorruptedFile()
    {
        var backupPath = $"{_filePath}.bad-{_timeProvider.GetUtcNow():yyyyMMdd-HHmmss}";
        if (File.Exists(backupPath))
        {
            backupPath = $"{backupPath}-{Guid.NewGuid():N}";
        }

        File.Move(_filePath, backupPath);
    }
}
