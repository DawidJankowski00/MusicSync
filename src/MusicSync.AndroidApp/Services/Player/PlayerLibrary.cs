using System.Globalization;

using PlayerStrings = MusicSync.AndroidApp.Resources.Strings.Player;

namespace MusicSync.AndroidApp.Services.Player;

/// <summary>
/// Wynik sprawdzenia pliku audio utworu na dysku.
/// </summary>
public sealed record ResolvedTrackFile(string FilePath, bool Exists);

/// <summary>
/// Odwzorowuje wpis <see cref="LibraryTrackEntry"/> na fizyczny plik w katalogu wspólnej biblioteki.
/// </summary>
public interface ITrackFileResolver
{
    ResolvedTrackFile Resolve(LibraryTrackEntry track);
}

/// <summary>
/// Sprawdza obecność pliku utworu w katalogu <c>Music/MusicSync/All</c>, blokując wyjście poza ten katalog.
/// </summary>
public sealed class FileSystemTrackFileResolver : ITrackFileResolver
{
    private readonly string _libraryAllRoot;
    private readonly string _libraryAllPrefix;

    public FileSystemTrackFileResolver(string libraryAllDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryAllDirectory);
        _libraryAllRoot = Path.GetFullPath(libraryAllDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        _libraryAllPrefix = _libraryAllRoot + Path.DirectorySeparatorChar;
    }

    public ResolvedTrackFile Resolve(LibraryTrackEntry track)
    {
        ArgumentNullException.ThrowIfNull(track);

        var fileName = track.FileName?.Trim();
        if (string.IsNullOrEmpty(fileName) ||
            fileName is "." or ".." ||
            fileName.IndexOfAny(['/', '\\']) >= 0)
        {
            return new ResolvedTrackFile(string.Empty, Exists: false);
        }

        var fullPath = Path.GetFullPath(Path.Combine(_libraryAllRoot, fileName));
        if (!fullPath.StartsWith(_libraryAllPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return new ResolvedTrackFile(string.Empty, Exists: false);
        }

        return new ResolvedTrackFile(fullPath, File.Exists(fullPath));
    }
}

/// <summary>
/// Model pojedynczego utworu gotowy do prezentacji na liście, w wyszukiwarce i w kolejce odtwarzania.
/// </summary>
public sealed record PlayerTrack(
    string TrackId,
    string Title,
    IReadOnlyList<string> Artists,
    string? Album,
    TimeSpan? Duration,
    string FileName,
    string FilePath,
    bool IsFileMissing)
{
    public string ArtistsDisplay => Artists.Count == 0 ? string.Empty : string.Join(", ", Artists);

    public bool IsPlayable => !IsFileMissing && !string.IsNullOrWhiteSpace(FilePath);
}

/// <summary>
/// Odtwarzalna kolejka wyliczona z playlisty z pominięciem utworów bez pliku na dysku.
/// </summary>
public sealed record PlaybackQueueSlice(IReadOnlyList<PlayerTrack> Tracks, int StartIndex);

/// <summary>
/// Playlista w bibliotece odtwarzacza (zsynchronizowana z indeksu albo wirtualna <c>Wszystkie utwory</c>).
/// </summary>
public sealed class PlayerPlaylist
{
    public PlayerPlaylist(
        string id,
        string name,
        string? url,
        IReadOnlyList<PlayerTrack> tracks,
        bool isAllTracks = false,
        DateTimeOffset? lastSyncedAtUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(tracks);

        Id = id;
        Name = name;
        Url = url;
        Tracks = tracks;
        PlayableTracks = tracks.Where(t => t.IsPlayable).ToList();
        IsAllTracks = isAllTracks;
        LastSyncedAtUtc = lastSyncedAtUtc;
        TotalDuration = CalculateTotalDuration(PlayableTracks);
    }

    public string Id { get; }

    public string Name { get; }

    public string? Url { get; }

    public IReadOnlyList<PlayerTrack> Tracks { get; }

    public IReadOnlyList<PlayerTrack> PlayableTracks { get; }

    public bool IsAllTracks { get; }

    public DateTimeOffset? LastSyncedAtUtc { get; }

    public int TrackCount => Tracks.Count;

    public int PlayableTrackCount => PlayableTracks.Count;

    public int MissingTrackCount => Tracks.Count - PlayableTracks.Count;

    public TimeSpan TotalDuration { get; }

    /// <summary>
    /// Buduje kolejkę wyłącznie z utworów dostępnych na dysku (brakujące pliki są pomijane).
    /// Gdy wskazany <paramref name="startTrackId"/> nie istnieje lub brakuje mu pliku, zwraca indeks początkowy <c>0</c>
    /// dla niepustej kolejki albo <c>-1</c>, gdy nic nie da się odtworzyć.
    /// </summary>
    public PlaybackQueueSlice BuildPlaybackQueue(string? startTrackId = null)
    {
        if (PlayableTracks.Count == 0)
        {
            return new PlaybackQueueSlice([], -1);
        }

        if (!string.IsNullOrWhiteSpace(startTrackId))
        {
            var normalizedId = startTrackId.Trim();
            for (var i = 0; i < PlayableTracks.Count; i++)
            {
                if (string.Equals(PlayableTracks[i].TrackId, normalizedId, StringComparison.Ordinal))
                {
                    return new PlaybackQueueSlice(PlayableTracks, i);
                }
            }
        }

        return new PlaybackQueueSlice(PlayableTracks, 0);
    }

    private static TimeSpan CalculateTotalDuration(IReadOnlyList<PlayerTrack> tracks)
    {
        var total = TimeSpan.Zero;
        foreach (var track in tracks)
        {
            if (track.Duration is { } duration && duration > TimeSpan.Zero)
            {
                total += duration;
            }
        }

        return total;
    }
}

/// <summary>
/// Niemutowalny widok biblioteki muzycznej zbudowany z <see cref="LibraryIndex"/> na potrzeby odtwarzacza.
/// </summary>
public sealed class PlayerLibrary
{
    public const string AllTracksPlaylistId = "all-tracks";
    public static string AllTracksPlaylistName => PlayerStrings.AllTracksPlaylistName;

    internal static readonly IComparer<string> PolishIgnoreCaseComparer =
        CultureInfo.GetCultureInfo("pl-PL").CompareInfo.GetStringComparer(CompareOptions.IgnoreCase);

    private readonly Dictionary<string, PlayerTrack> _tracksById;

    public PlayerLibrary(
        PlayerPlaylist allTracks,
        IReadOnlyList<PlayerPlaylist> playlists,
        IReadOnlyDictionary<string, PlayerTrack> tracksById)
    {
        AllTracks = allTracks ?? throw new ArgumentNullException(nameof(allTracks));
        Playlists = playlists ?? throw new ArgumentNullException(nameof(playlists));
        _tracksById = new Dictionary<string, PlayerTrack>(tracksById ?? throw new ArgumentNullException(nameof(tracksById)), StringComparer.Ordinal);
        MissingTracks = allTracks.Tracks.Where(t => t.IsFileMissing).ToList();
    }

    public PlayerPlaylist AllTracks { get; }

    public IReadOnlyList<PlayerPlaylist> Playlists { get; }

    public IReadOnlyList<PlayerTrack> Tracks => AllTracks.Tracks;

    public IReadOnlyList<PlayerTrack> MissingTracks { get; }

    public PlayerTrack? FindTrack(string? trackId) =>
        !string.IsNullOrWhiteSpace(trackId) && _tracksById.TryGetValue(trackId.Trim(), out var track)
            ? track
            : null;

    public PlayerPlaylist? FindPlaylist(string? playlistId)
    {
        if (string.IsNullOrWhiteSpace(playlistId))
        {
            return null;
        }

        var trimmed = playlistId.Trim();
        if (string.Equals(trimmed, AllTracksPlaylistId, StringComparison.OrdinalIgnoreCase))
        {
            return AllTracks;
        }

        var normalized = LibraryIndex.NormalizePlaylistUrl(trimmed);
        return Playlists.FirstOrDefault(p =>
            string.Equals(p.Id, trimmed, StringComparison.Ordinal) ||
            (!string.IsNullOrEmpty(normalized) && string.Equals(p.Id, normalized, StringComparison.Ordinal)));
    }
}

/// <summary>
/// Buduje <see cref="PlayerLibrary"/> z indeksu biblioteki oraz stanu plików na dysku.
/// </summary>
public static class PlayerLibraryBuilder
{
    public static PlayerLibrary Build(LibraryIndex index, string libraryAllDirectory) =>
        Build(index, new FileSystemTrackFileResolver(libraryAllDirectory));

    public static PlayerLibrary Build(LibraryIndex index, ITrackFileResolver fileResolver)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(fileResolver);

        var resolvedTracks = new Dictionary<string, PlayerTrack>(StringComparer.Ordinal);
        foreach (var (_, entry) in index.Tracks)
        {
            var track = CreatePlayerTrack(entry, fileResolver);
            resolvedTracks[track.TrackId] = track;
        }

        // Intentionally use the same Polish diacritic-aware collation regardless of UI language so track and playlist ordering stays identical in EN and PL.
        var sortedAllTracks = resolvedTracks.Values
            .OrderBy(t => t.Title, PlayerLibrary.PolishIgnoreCaseComparer)
            .ThenBy(t => t.ArtistsDisplay, PlayerLibrary.PolishIgnoreCaseComparer)
            .ThenBy(t => t.TrackId, StringComparer.Ordinal)
            .ToList();

        var allTracksPlaylist = new PlayerPlaylist(
            id: PlayerLibrary.AllTracksPlaylistId,
            name: PlayerLibrary.AllTracksPlaylistName,
            url: null,
            tracks: sortedAllTracks,
            isAllTracks: true);

        var playlists = new List<PlayerPlaylist>(index.Playlists.Count);
        foreach (var entry in index.Playlists)
        {
            playlists.Add(CreatePlaylist(entry, resolvedTracks));
        }

        return new PlayerLibrary(allTracksPlaylist, playlists, resolvedTracks);
    }

    public static Task<PlayerLibrary> LoadAsync(
        ILibraryIndexStore store,
        string libraryAllDirectory,
        CancellationToken cancellationToken = default) =>
        LoadAsync(store, new FileSystemTrackFileResolver(libraryAllDirectory), cancellationToken);

    public static async Task<PlayerLibrary> LoadAsync(
        ILibraryIndexStore store,
        ITrackFileResolver fileResolver,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(fileResolver);

        var index = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        return Build(index, fileResolver);
    }

    private static PlayerTrack CreatePlayerTrack(LibraryTrackEntry entry, ITrackFileResolver resolver)
    {
        var resolved = resolver.Resolve(entry);
        var title = string.IsNullOrWhiteSpace(entry.Title)
            ? FallbackTitle(entry.FileName)
            : entry.Title.Trim();
        var duration = entry.DurationSeconds is >= 0
            ? TimeSpan.FromSeconds(entry.DurationSeconds.Value)
            : (TimeSpan?)null;
        var artists = entry.Artists?
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Select(a => a.Trim())
            .ToList() ?? [];

        return new PlayerTrack(
            TrackId: entry.TrackId,
            Title: title,
            Artists: artists,
            Album: string.IsNullOrWhiteSpace(entry.Album) ? null : entry.Album.Trim(),
            Duration: duration,
            FileName: entry.FileName,
            FilePath: resolved.FilePath,
            IsFileMissing: !resolved.Exists);
    }

    private static PlayerPlaylist CreatePlaylist(
        SyncedPlaylistEntry entry,
        IReadOnlyDictionary<string, PlayerTrack> resolvedTracks)
    {
        var tracks = new List<PlayerTrack>(entry.TrackIds.Count);
        foreach (var trackId in entry.TrackIds)
        {
            if (resolvedTracks.TryGetValue(trackId, out var track))
            {
                tracks.Add(track);
            }
        }

        var id = LibraryIndex.NormalizePlaylistUrl(entry.Url);
        if (string.IsNullOrWhiteSpace(id))
        {
            id = entry.Url.Trim();
        }

        var name = string.IsNullOrWhiteSpace(entry.Name) ? PlayerStrings.DefaultPlaylistName : entry.Name.Trim();
        return new PlayerPlaylist(
            id: id,
            name: name,
            url: id,
            tracks: tracks,
            isAllTracks: false,
            lastSyncedAtUtc: entry.LastSyncedAtUtc);
    }

    private static string FallbackTitle(string fileName)
    {
        var withoutExt = Path.GetFileNameWithoutExtension(fileName);
        return string.IsNullOrWhiteSpace(withoutExt) ? fileName : withoutExt;
    }
}
