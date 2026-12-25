using System.Text.Json;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Wpis pojedynczego utworu zapisanego raz w wspólnej bibliotece na telefonie (<c>Music/MusicSync/All</c>).
/// </summary>
public sealed record LibraryTrackEntry(
    string TrackId,
    string FileName,
    string Title,
    List<string> Artists,
    string? Album = null,
    int? DurationSeconds = null,
    long SizeBytes = 0,
    string? Sha256 = null,
    DateTimeOffset? AddedAtUtc = null);

/// <summary>
/// Zsynchronizowana playlista zapisana w indeksie biblioteki (źródło dla pliku <c>.m3u8</c>).
/// </summary>
/// <param name="IsFromJob">Made from an album or track job, so it is not an old folder waiting for a Spotify link.</param>
public sealed record SyncedPlaylistEntry(
    string Url,
    string Name,
    List<string> TrackIds,
    DateTimeOffset? LastSyncedAtUtc = null,
    int LastAddedCount = 0,
    int LastRemovedCount = 0,
    string? FileName = null,
    bool IsFromJob = false);

/// <summary>
/// Plik <c>library-index.json</c> jest uszkodzony i nie daje się odczytać jako poprawny JSON.
/// Aby nie utracić mapowania <c>trackId → plik</c>, magazyn przenosi uszkodzony plik do kopii zapasowej.
/// </summary>
public sealed class LibraryIndexCorruptedException : Exception
{
    public LibraryIndexCorruptedException(string filePath, string backupFilePath, JsonException innerException)
        : base($"Plik indeksu biblioteki '{filePath}' jest uszkodzony. Przeniesiono go do '{backupFilePath}'.", innerException)
    {
        FilePath = filePath;
        BackupFilePath = backupFilePath;
    }

    public string FilePath { get; }

    public string BackupFilePath { get; }
}

/// <summary>
/// Zserializowana postać indeksu biblioteki (<c>library-index.json</c>).
/// </summary>
public sealed record LibraryIndexData(
    int Version,
    Dictionary<string, LibraryTrackEntry> Tracks,
    List<SyncedPlaylistEntry> Playlists);

/// <summary>
/// Kontrakt trwałego odczytu i zapisu indeksu biblioteki w katalogu aplikacji.
/// </summary>
public interface ILibraryIndexStore
{
    /// <summary>
    /// Wczytuje indeks z pamięci trwałej albo zwraca pusty, gdy plik jeszcze nie istnieje.
    /// Jeśli istniejący plik JSON jest uszkodzony, implementacja przenosi go do kopii zapasowej
    /// (<c>.bad-...</c>) i rzuca <see cref="LibraryIndexCorruptedException"/>, aby nie nadpisać go pustym indeksem.
    /// </summary>
    Task<LibraryIndex> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(LibraryIndex index, CancellationToken cancellationToken = default);
}

/// <summary>
/// Indeks wspólnej biblioteki utworów (<c>trackId → plik w Music/MusicSync/All</c>) oraz żywych playlist.
/// Utwory usunięte ze wszystkich playlist pozostają w bibliotece (zgodnie z decyzją Q4: bez playlisty „Inne”, bez kasowania).
/// </summary>
public sealed class LibraryIndex
{
    public const string DefaultLibrarySubfolder = "All";
    public const int CurrentSchemaVersion = 1;

    private readonly Dictionary<string, LibraryTrackEntry> _tracks = new(StringComparer.Ordinal);
    private readonly List<SyncedPlaylistEntry> _playlists = [];

    public IReadOnlyDictionary<string, LibraryTrackEntry> Tracks => _tracks;

    public IReadOnlyList<SyncedPlaylistEntry> Playlists => _playlists;

    public bool ContainsTrack(string? trackId) =>
        !string.IsNullOrWhiteSpace(trackId) && _tracks.ContainsKey(trackId.Trim());

    public bool TryGetTrack(string? trackId, out LibraryTrackEntry? entry)
    {
        if (string.IsNullOrWhiteSpace(trackId))
        {
            entry = null;
            return false;
        }

        return _tracks.TryGetValue(trackId.Trim(), out entry);
    }

    public void UpsertTrack(LibraryTrackEntry track)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentException.ThrowIfNullOrWhiteSpace(track.TrackId);
        ArgumentException.ThrowIfNullOrWhiteSpace(track.FileName);

        var normalizedId = track.TrackId.Trim();
        var artists = track.Artists?.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).ToList() ?? [];
        _tracks[normalizedId] = track with
        {
            TrackId = normalizedId,
            FileName = track.FileName.Trim(),
            Artists = artists
        };
    }

    public bool RemoveTrack(string? trackId) =>
        !string.IsNullOrWhiteSpace(trackId) && _tracks.Remove(trackId.Trim());

    public SyncedPlaylistEntry? FindPlaylistByUrl(string? url)
    {
        var normalized = NormalizePlaylistUrl(url);
        if (string.IsNullOrEmpty(normalized))
        {
            return null;
        }

        // NormalizePlaylistUrl ujednolica schemat i host do małych liter, natomiast ID Spotify (base62) rozróżnia wielkość liter.
        return _playlists.FirstOrDefault(p =>
            string.Equals(NormalizePlaylistUrl(p.Url), normalized, StringComparison.Ordinal));
    }

    public void UpsertPlaylist(SyncedPlaylistEntry playlist)
    {
        ArgumentNullException.ThrowIfNull(playlist);
        ArgumentException.ThrowIfNullOrWhiteSpace(playlist.Url);

        var normalizedUrl = NormalizePlaylistUrl(playlist.Url);
        var cleanTrackIds = playlist.TrackIds?
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .ToList() ?? [];

        var existingIndex = _playlists.FindIndex(p =>
            string.Equals(NormalizePlaylistUrl(p.Url), normalizedUrl, StringComparison.Ordinal));

        var fileName = string.IsNullOrWhiteSpace(playlist.FileName)
            ? (existingIndex >= 0 ? _playlists[existingIndex].FileName : null)
            : playlist.FileName.Trim();

        var stored = playlist with
        {
            Url = normalizedUrl,
            Name = playlist.Name?.Trim() ?? string.Empty,
            TrackIds = cleanTrackIds,
            FileName = fileName
        };

        if (existingIndex >= 0)
        {
            _playlists[existingIndex] = stored;
        }
        else
        {
            _playlists.Add(stored);
        }
    }

    public bool RemovePlaylist(string? url)
    {
        var normalizedUrl = NormalizePlaylistUrl(url);
        if (string.IsNullOrEmpty(normalizedUrl))
        {
            return false;
        }

        var removed = _playlists.RemoveAll(p =>
            string.Equals(NormalizePlaylistUrl(p.Url), normalizedUrl, StringComparison.Ordinal));
        return removed > 0;
    }

    /// <summary>
    /// Zwraca utwory nadal obecne w bibliotece, których nie ma już na żadnej zsynchronizowanej playliście (decyzja Q4).
    /// </summary>
    public IReadOnlyList<LibraryTrackEntry> GetUnassignedTracks()
    {
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var playlist in _playlists)
        {
            foreach (var trackId in playlist.TrackIds)
            {
                assigned.Add(trackId);
            }
        }

        return _tracks.Values
            .Where(track => !assigned.Contains(track.TrackId))
            .OrderBy(track => track.FileName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(track => track.TrackId, StringComparer.Ordinal)
            .ToList();
    }

    public LibraryIndexData ToData()
    {
        var tracksCopy = _tracks.ToDictionary(
            pair => pair.Key,
            pair => pair.Value with { Artists = [.. pair.Value.Artists] },
            StringComparer.Ordinal);

        var playlistsCopy = _playlists
            .Select(p => p with { TrackIds = [.. p.TrackIds] })
            .ToList();

        return new LibraryIndexData(CurrentSchemaVersion, tracksCopy, playlistsCopy);
    }

    public static LibraryIndex FromData(LibraryIndexData? data)
    {
        var index = new LibraryIndex();
        if (data is null)
        {
            return index;
        }

        if (data.Tracks is not null)
        {
            foreach (var (_, entry) in data.Tracks)
            {
                if (entry is not null &&
                    !string.IsNullOrWhiteSpace(entry.TrackId) &&
                    !string.IsNullOrWhiteSpace(entry.FileName))
                {
                    index.UpsertTrack(entry);
                }
            }
        }

        if (data.Playlists is not null)
        {
            foreach (var playlist in data.Playlists)
            {
                if (playlist is not null && !string.IsNullOrWhiteSpace(playlist.Url))
                {
                    index.UpsertPlaylist(playlist);
                }
            }
        }

        return index;
    }

    /// <summary>
    /// Kanonizuje adres playlisty (usuwa parametry <c>?si=...</c>, fragmenty, końcowe ukośniki oraz prefiks <c>/intl-*/</c>),
    /// aby ponowne udostępnienie tej samej playlisty trafiało do istniejącego wpisu.
    /// </summary>
    public static string NormalizePlaylistUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return string.Empty;
        }

        var trimmed = url.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return trimmed.TrimEnd('/');
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 3 &&
            segments[0].StartsWith("intl-", StringComparison.OrdinalIgnoreCase))
        {
            path = "/" + string.Join('/', segments.Skip(1));
        }

        var builder = new UriBuilder(uri.Scheme.ToLowerInvariant(), uri.Host.ToLowerInvariant(), uri.IsDefaultPort ? -1 : uri.Port, path);
        return builder.Uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }
}

/// <summary>
/// Zapisuje i odczytuje <see cref="LibraryIndex"/> jako plik JSON w katalogu danych aplikacji,
/// używając zapisu przez plik tymczasowy i atomową podmianę.
/// </summary>
public sealed class JsonLibraryIndexStore : ILibraryIndexStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly string _filePath;

    public JsonLibraryIndexStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
    }

    /// <summary>
    /// Wczytuje indeks z pliku JSON albo zwraca pusty, gdy plik jeszcze nie istnieje.
    /// Jeśli plik jest uszkodzony (<see cref="JsonException"/>), przenosi go do
    /// <c>library-index.json.bad-&lt;znacznik&gt;</c> przed rzuceniem <see cref="LibraryIndexCorruptedException"/>.
    /// </summary>
    public async Task<LibraryIndex> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath))
        {
            return new LibraryIndex();
        }

        try
        {
            LibraryIndexData? data;
            // Strumień musi zostać zamknięty przed File.Move na Windows.
            await using (var stream = File.OpenRead(_filePath))
            {
                data = await JsonSerializer.DeserializeAsync<LibraryIndexData>(stream, SerializerOptions, cancellationToken)
                    .ConfigureAwait(false);
            }

            return LibraryIndex.FromData(data);
        }
        catch (JsonException ex)
        {
            var backupPath = $"{_filePath}.bad-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}";
            if (File.Exists(backupPath))
            {
                backupPath = $"{backupPath}-{Guid.NewGuid():N}";
            }

            File.Move(_filePath, backupPath);
            throw new LibraryIndexCorruptedException(_filePath, backupPath, ex);
        }
    }

    public async Task SaveAsync(LibraryIndex index, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(index);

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
                await JsonSerializer.SerializeAsync(stream, index.ToData(), SerializerOptions, cancellationToken)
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
}
