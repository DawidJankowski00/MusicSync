using System.Text.Json;
using System.Text.Json.Serialization;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Services.Player;

[JsonConverter(typeof(CamelCaseEnumConverter<PlaybackHistoryItemKind>))]
public enum PlaybackHistoryItemKind
{
    Playlist,
    Track
}

/// <summary>
/// Wpis historii ostatnio odtwarzanych pozycji (playlisty albo pojedynczego utworu).
/// </summary>
public sealed record PlaybackHistoryEntry(
    PlaybackHistoryItemKind Kind,
    string ItemId,
    string Title,
    string? Subtitle,
    DateTimeOffset PlayedAtUtc);

/// <summary>
/// Zserializowana postać historii odtwarzania (<c>playback-history.json</c>).
/// </summary>
public sealed record PlaybackHistoryData(
    int Version,
    List<PlaybackHistoryEntry> Entries);

/// <summary>
/// Kontrakt trwałego odczytu i dopisywania historii ostatnio odtwarzanych pozycji.
/// </summary>
public interface IPlaybackHistoryStore
{
    Task<IReadOnlyList<PlaybackHistoryEntry>> LoadAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PlaybackHistoryEntry>> RecordAsync(
        PlaybackHistoryEntry entry,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PlaybackHistoryEntry>> RecordPlaylistAsync(
        PlayerPlaylist playlist,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PlaybackHistoryEntry>> RecordTrackAsync(
        PlayerTrack track,
        CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Przechowuje ostatnio odtwarzane pozycje w pliku JSON w katalogu aplikacji:
/// najnowsze na górze, bez duplikatów, z limitem 20 wpisów i zabezpieczeniem przed uszkodzonym plikiem.
/// </summary>
public sealed class JsonPlaybackHistoryStore : IPlaybackHistoryStore
{
    public const int DefaultMaxEntries = 20;
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = CreateSerializerOptions();

    private readonly string _filePath;
    private readonly int _maxEntries;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JsonPlaybackHistoryStore(
        string filePath,
        int maxEntries = DefaultMaxEntries,
        TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (maxEntries <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEntries), "History limit must be positive.");
        }

        _filePath = filePath;
        _maxEntries = maxEntries;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<PlaybackHistoryEntry>> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await LoadUnlockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<PlaybackHistoryEntry>> RecordAsync(
        PlaybackHistoryEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.ItemId);

        var normalizedId = NormalizeItemId(entry.Kind, entry.ItemId);
        var normalizedEntry = entry with
        {
            ItemId = normalizedId,
            Title = string.IsNullOrWhiteSpace(entry.Title) ? normalizedId : entry.Title.Trim(),
            Subtitle = string.IsNullOrWhiteSpace(entry.Subtitle) ? null : entry.Subtitle.Trim(),
            PlayedAtUtc = entry.PlayedAtUtc == default ? _timeProvider.GetUtcNow() : entry.PlayedAtUtc
        };

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = await LoadUnlockedAsync(cancellationToken).ConfigureAwait(false);
            entries.RemoveAll(existing =>
                existing.Kind == normalizedEntry.Kind &&
                string.Equals(NormalizeItemId(existing.Kind, existing.ItemId), normalizedId, StringComparison.Ordinal));

            entries.Insert(0, normalizedEntry);
            if (entries.Count > _maxEntries)
            {
                entries.RemoveRange(_maxEntries, entries.Count - _maxEntries);
            }

            await SaveUnlockedAsync(entries, cancellationToken).ConfigureAwait(false);
            return entries.AsReadOnly();
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<IReadOnlyList<PlaybackHistoryEntry>> RecordPlaylistAsync(
        PlayerPlaylist playlist,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(playlist);

        var subtitle = BrowseTree.TrackCountLabel(playlist.PlayableTrackCount);
        var entry = new PlaybackHistoryEntry(
            PlaybackHistoryItemKind.Playlist,
            playlist.Id,
            playlist.Name,
            subtitle,
            _timeProvider.GetUtcNow());

        return RecordAsync(entry, cancellationToken);
    }

    public Task<IReadOnlyList<PlaybackHistoryEntry>> RecordTrackAsync(
        PlayerTrack track,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(track);

        var entry = new PlaybackHistoryEntry(
            PlaybackHistoryItemKind.Track,
            track.TrackId,
            track.Title,
            string.IsNullOrWhiteSpace(track.ArtistsDisplay) ? null : track.ArtistsDisplay,
            _timeProvider.GetUtcNow());

        return RecordAsync(entry, cancellationToken);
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

    private async Task<List<PlaybackHistoryEntry>> LoadUnlockedAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
        {
            return [];
        }

        try
        {
            PlaybackHistoryData? data;
            // Strumień musi zostać zamknięty przed File.Move na Windows.
            await using (var stream = File.OpenRead(_filePath))
            {
                data = await JsonSerializer.DeserializeAsync<PlaybackHistoryData>(stream, SerializerOptions, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (data?.Entries is null)
            {
                return [];
            }

            return SanitizeEntries(data.Entries);
        }
        catch (JsonException)
        {
            BackupCorruptedFile();
            return [];
        }
    }

    private List<PlaybackHistoryEntry> SanitizeEntries(IEnumerable<PlaybackHistoryEntry> rawEntries)
    {
        var result = new List<PlaybackHistoryEntry>();
        var seen = new HashSet<(PlaybackHistoryItemKind Kind, string ItemId)>();

        foreach (var entry in rawEntries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.ItemId))
            {
                continue;
            }

            var normalizedId = NormalizeItemId(entry.Kind, entry.ItemId);
            if (!seen.Add((entry.Kind, normalizedId)))
            {
                continue;
            }

            result.Add(entry with
            {
                ItemId = normalizedId,
                Title = string.IsNullOrWhiteSpace(entry.Title) ? normalizedId : entry.Title.Trim(),
                Subtitle = string.IsNullOrWhiteSpace(entry.Subtitle) ? null : entry.Subtitle.Trim()
            });

            if (result.Count >= _maxEntries)
            {
                break;
            }
        }

        return result;
    }

    private void BackupCorruptedFile()
    {
        if (!File.Exists(_filePath))
        {
            return;
        }

        var backupPath = $"{_filePath}.bad-{_timeProvider.GetUtcNow():yyyyMMdd-HHmmss}";
        if (File.Exists(backupPath))
        {
            backupPath = $"{backupPath}-{Guid.NewGuid():N}";
        }

        File.Move(_filePath, backupPath);
    }

    private async Task SaveUnlockedAsync(List<PlaybackHistoryEntry> entries, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var payload = new PlaybackHistoryData(CurrentSchemaVersion, entries);
            await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, payload, SerializerOptions, cancellationToken)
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

    private static string NormalizeItemId(PlaybackHistoryItemKind kind, string itemId)
    {
        var trimmed = itemId.Trim();
        if (kind == PlaybackHistoryItemKind.Playlist &&
            !string.Equals(trimmed, PlayerLibrary.AllTracksPlaylistId, StringComparison.OrdinalIgnoreCase))
        {
            var normalized = LibraryIndex.NormalizePlaylistUrl(trimmed);
            if (!string.IsNullOrEmpty(normalized))
            {
                return normalized;
            }
        }

        return trimmed;
    }

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = MusicSyncJson.CreateOptions();
        options.WriteIndented = true;
        return options;
    }
}
