using MusicSync.AndroidApp.Localization;
using PlayerStrings = MusicSync.AndroidApp.Resources.Strings.Player;

namespace MusicSync.AndroidApp.Services.Player;

/// <summary>Rodzaj węzła drzewa przeglądania (Android Auto).</summary>
public enum BrowseNodeKind
{
    Root,
    Folder,
    Playlist,
    Track
}

/// <summary>
/// Węzeł drzewa przeglądania: katalog, playlista (przeglądalna i odtwarzalna) albo utwór (odtwarzalny).
/// </summary>
public sealed record BrowseNode(
    string MediaId,
    string Title,
    string? Subtitle,
    BrowseNodeKind Kind,
    bool IsBrowsable,
    bool IsPlayable,
    PlayerPlaylist? Playlist = null,
    PlayerTrack? Track = null);

/// <summary>
/// Co zagrać po wybraniu węzła: playlista od wskazanego utworu albo pojedynczy utwór.
/// </summary>
public sealed record BrowsePlayRequest(PlayerPlaylist? Playlist, string? StartTrackId, PlayerTrack? Track)
{
    public static BrowsePlayRequest ForPlaylist(PlayerPlaylist playlist, string? startTrackId = null) =>
        new(playlist, startTrackId, null);

    public static BrowsePlayRequest ForTrack(PlayerTrack track) => new(null, null, track);
}

/// <summary>
/// Drzewo przeglądania biblioteki dla Android Auto (bez zależności od Androida):
/// korzeń → „Ostatnio odtwarzane”, „Playlisty” (każda z utworami) i „Wszystkie utwory”.
/// Identyfikatory węzłów są stabilne, więc auto może je zapamiętać i poprosić o nie później.
/// Pokazywane są tylko utwory z plikiem na telefonie (auto gra offline).
/// </summary>
public static class BrowseTree
{
    public const string RootId = "root";
    public const string RecentId = "recent";
    public const string PlaylistsId = "playlists";

    public static string RecentTitle => PlayerStrings.BrowseRecentTitle;
    public static string PlaylistsTitle => PlayerStrings.BrowsePlaylistsTitle;

    // „|” nie występuje w adresach playlist Spotify ani w identyfikatorach utworów.
    private const char Separator = '|';
    private const string PlaylistPrefix = "playlist|";
    private const string TrackPrefix = "track|";

    /// <summary>Węzeł „Wszystkie utwory” to wirtualna playlista biblioteki.</summary>
    public static string AllTracksId { get; } = PlaylistNodeId(PlayerLibrary.AllTracksPlaylistId);

    public static BrowseNode Root { get; } = new(RootId, "MusicSync", null, BrowseNodeKind.Root, IsBrowsable: true, IsPlayable: false);

    public static string PlaylistNodeId(string playlistId) => PlaylistPrefix + playlistId;

    /// <summary>Utwór w kontekście playlisty (gra całą playlistę od niego) albo samodzielny (gdy <paramref name="playlistId"/> pusty).</summary>
    public static string TrackNodeId(string trackId, string? playlistId = null) =>
        TrackPrefix + (playlistId ?? string.Empty) + Separator + trackId;

    /// <summary>Dzieci węzła albo <c>null</c>, gdy węzeł nie istnieje (albo nie jest przeglądalny).</summary>
    public static IReadOnlyList<BrowseNode>? GetChildren(
        string? parentId,
        PlayerLibrary library,
        IReadOnlyList<PlaybackHistoryEntry> history)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(history);

        switch (parentId)
        {
            case RootId:
                return
                [
                    new BrowseNode(RecentId, RecentTitle, null, BrowseNodeKind.Folder, IsBrowsable: true, IsPlayable: false),
                    new BrowseNode(PlaylistsId, PlaylistsTitle, null, BrowseNodeKind.Folder, IsBrowsable: true, IsPlayable: false),
                    PlaylistNode(library.AllTracks)
                ];
            case RecentId:
                return RecentNodes(library, history);
            case PlaylistsId:
                return library.Playlists.Select(PlaylistNode).ToList();
        }

        if (TryParsePlaylistId(parentId, out var playlistId) && library.FindPlaylist(playlistId) is { } playlist)
        {
            return playlist.PlayableTracks.Select(t => TrackNode(t, playlist)).ToList();
        }

        return null;
    }

    /// <summary>Pojedynczy węzeł po identyfikatorze albo <c>null</c>.</summary>
    public static BrowseNode? GetItem(string? mediaId, PlayerLibrary library, IReadOnlyList<PlaybackHistoryEntry> history)
    {
        ArgumentNullException.ThrowIfNull(library);

        switch (mediaId)
        {
            case RootId:
                return Root;
            case RecentId or PlaylistsId:
                return GetChildren(RootId, library, history)!.First(n => n.MediaId == mediaId);
        }

        if (TryParsePlaylistId(mediaId, out var playlistId))
        {
            return library.FindPlaylist(playlistId) is { } playlist ? PlaylistNode(playlist) : null;
        }

        if (TryParseTrackId(mediaId, out var contextId, out var trackId) &&
            library.FindTrack(trackId) is { IsPlayable: true } track)
        {
            var context = contextId.Length == 0 ? null : library.FindPlaylist(contextId);
            return TrackNode(track, context);
        }

        return null;
    }

    /// <summary>
    /// Co zagrać po wybraniu węzła w aucie. Utwór z playlisty gra całą playlistę od siebie;
    /// samodzielny utwór (historia, wyszukiwanie) gra sam. <c>null</c>, gdy nie ma czego zagrać.
    /// </summary>
    public static BrowsePlayRequest? ResolvePlay(string? mediaId, PlayerLibrary library)
    {
        ArgumentNullException.ThrowIfNull(library);

        if (TryParsePlaylistId(mediaId, out var playlistId))
        {
            return library.FindPlaylist(playlistId) is { PlayableTrackCount: > 0 } playlist
                ? BrowsePlayRequest.ForPlaylist(playlist)
                : null;
        }

        if (!TryParseTrackId(mediaId, out var contextId, out var trackId) ||
            library.FindTrack(trackId) is not { IsPlayable: true } track)
        {
            return null;
        }

        if (contextId.Length > 0 &&
            library.FindPlaylist(contextId) is { } context &&
            context.PlayableTracks.Any(t => t.TrackId == track.TrackId))
        {
            return BrowsePlayRequest.ForPlaylist(context, track.TrackId);
        }

        return BrowsePlayRequest.ForTrack(track);
    }

    /// <summary>Wyniki wyszukiwania w aucie: najpierw playlisty, potem utwory (tylko z plikiem).</summary>
    public static IReadOnlyList<BrowseNode> Search(string? query, PlayerLibrary library)
    {
        ArgumentNullException.ThrowIfNull(library);

        var result = LibrarySearch.Search(library, query, includeMissingTracks: false);
        return result.Playlists.Select(PlaylistNode)
            .Concat(result.Tracks.Select(t => TrackNode(t, null)))
            .ToList();
    }

    /// <summary>
    /// Polecenie głosowe („zagraj X w MusicSync”): pierwsza pasująca playlista z plikami, w drugiej
    /// kolejności pierwszy pasujący utwór. Puste zapytanie („zagraj muzykę”) gra wszystkie utwory.
    /// </summary>
    public static BrowsePlayRequest? ResolveSearchPlay(string? query, PlayerLibrary library)
    {
        ArgumentNullException.ThrowIfNull(library);

        if (string.IsNullOrWhiteSpace(query))
        {
            return library.AllTracks.PlayableTrackCount > 0 ? BrowsePlayRequest.ForPlaylist(library.AllTracks) : null;
        }

        var result = LibrarySearch.Search(library, query, includeMissingTracks: false);
        if (result.Playlists.FirstOrDefault(p => p.PlayableTrackCount > 0) is { } playlist)
        {
            return BrowsePlayRequest.ForPlaylist(playlist);
        }

        return result.Tracks.FirstOrDefault() is { } track ? BrowsePlayRequest.ForTrack(track) : null;
    }

    /// <summary>Strona wyników (auto prosi o listy stronami); poza zakresem — pusta lista.</summary>
    public static IReadOnlyList<T> Page<T>(IReadOnlyList<T> items, int page, int pageSize)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (page < 0 || pageSize <= 0)
        {
            return items;
        }

        var start = (long)page * pageSize;
        return start >= items.Count ? [] : items.Skip((int)start).Take(pageSize).ToList();
    }

    /// <summary>Localized track count label (e.g. "1 track", "3 tracks").</summary>
    public static string TrackCountLabel(int count)
    {
        if (count == 1)
        {
            return Text.Format(PlayerStrings.TrackCountOne, count);
        }

        var lastTwo = count % 100;
        var last = count % 10;
        return last is >= 2 and <= 4 && lastTwo is < 12 or > 14
            ? Text.Format(PlayerStrings.TrackCountFew, count)
            : Text.Format(PlayerStrings.TrackCountMany, count);
    }

    private static List<BrowseNode> RecentNodes(PlayerLibrary library, IReadOnlyList<PlaybackHistoryEntry> history)
    {
        var nodes = new List<BrowseNode>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in history)
        {
            BrowseNode? node = entry.Kind switch
            {
                PlaybackHistoryItemKind.Playlist when library.FindPlaylist(entry.ItemId) is { } playlist => PlaylistNode(playlist),
                PlaybackHistoryItemKind.Track when library.FindTrack(entry.ItemId) is { IsPlayable: true } track => TrackNode(track, null),
                _ => null
            };

            if (node is not null && seen.Add(node.MediaId))
            {
                nodes.Add(node);
            }
        }

        return nodes;
    }

    private static BrowseNode PlaylistNode(PlayerPlaylist playlist) =>
        new(PlaylistNodeId(playlist.Id),
            playlist.Name,
            TrackCountLabel(playlist.PlayableTrackCount),
            BrowseNodeKind.Playlist,
            IsBrowsable: true,
            IsPlayable: playlist.PlayableTrackCount > 0,
            Playlist: playlist);

    private static BrowseNode TrackNode(PlayerTrack track, PlayerPlaylist? context) =>
        new(TrackNodeId(track.TrackId, context?.Id),
            track.Title,
            track.ArtistsDisplay,
            BrowseNodeKind.Track,
            IsBrowsable: false,
            IsPlayable: true,
            Playlist: context,
            Track: track);

    private static bool TryParsePlaylistId(string? mediaId, out string playlistId)
    {
        playlistId = string.Empty;
        if (mediaId is null || !mediaId.StartsWith(PlaylistPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        playlistId = mediaId[PlaylistPrefix.Length..];
        return playlistId.Length > 0;
    }

    private static bool TryParseTrackId(string? mediaId, out string contextId, out string trackId)
    {
        contextId = string.Empty;
        trackId = string.Empty;
        if (mediaId is null || !mediaId.StartsWith(TrackPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = mediaId[TrackPrefix.Length..];
        var split = rest.LastIndexOf(Separator);
        if (split < 0)
        {
            return false;
        }

        contextId = rest[..split];
        trackId = rest[(split + 1)..];
        return trackId.Length > 0;
    }
}
