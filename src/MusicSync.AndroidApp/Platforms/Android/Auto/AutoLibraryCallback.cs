using AndroidX.Media3.Common;
using AndroidX.Media3.Session;
using Google.Common.Util.Concurrent;
using MusicSync.AndroidApp.Playback;
using MusicSync.AndroidApp.Services.Player;
using static AndroidX.Media3.Session.MediaLibraryService;
using Media3MediaMetadata = AndroidX.Media3.Common.MediaMetadata;

using MusicSync.AndroidApp.Resources.Strings;

namespace MusicSync.AndroidApp.Auto;

/// <summary>
/// Drzewo przeglądania i wyszukiwanie dla Android Auto (MediaLibrarySession). Węzły buduje
/// <see cref="BrowseTree"/>; tu tylko zamiana na elementy Media3, okładki i odtwarzanie wybranej pozycji
/// przez kontroler aplikacji (ta sama kolejka, historia i wznowienie co przy wyborze na telefonie).
/// </summary>
internal sealed class AutoLibraryCallback : Java.Lang.Object, MediaLibrarySession.ICallback
{
    public const string LogTag = "MusicSyncAuto";

    // Auto pyta o drzewo wiele razy z rzędu (korzeń, katalog, strona) — biblioteka z dysku żyje chwilę.
    private static readonly TimeSpan LibraryCacheTime = TimeSpan.FromSeconds(10);

    private readonly AndroidPlaybackController _controller;
    private readonly IPlaybackHistoryStore _history;
    private readonly AutoArtwork _artwork;
    private readonly object _cacheLock = new();
    private Task<PlayerLibrary>? _library;
    private DateTime _libraryLoadedUtc;

    public AutoLibraryCallback(AndroidPlaybackController controller, IPlaybackHistoryStore history, ICoverArtSource covers)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _artwork = new AutoArtwork(covers);
    }

    /// <summary>
    /// Pełne komendy odtwarzacza i biblioteki dla każdego kontrolera. Domyślnie Media3 1.11 daje kontrolerom
    /// spoza listy zaufanych (bez MEDIA_CONTENT_CONTROL, np. Android Auto przez MediaBrowserCompat) okrojony
    /// zestaw bez ustawiania kolejki — wybór utworu w aucie (playFromMediaId) i polecenie głosowe
    /// (playFromSearch) przepadały bez śladu w logu (sprawdzone na emulatorze).
    /// </summary>
    public MediaSession.ConnectionResult OnConnect(MediaSession? session, MediaSession.ControllerInfo? controller)
    {
        Android.Util.Log.Debug(LogTag, $"Controller connected: {controller?.PackageName}");
        return MediaSession.ConnectionResult.Accept(
            MediaSession.ConnectionResult.DefaultSessionAndLibraryCommands!,
            MediaSession.ConnectionResult.DefaultPlayerCommands!)!;
    }

    public IListenableFuture OnGetLibraryRoot(MediaLibrarySession? session, MediaSession.ControllerInfo? browser, LibraryParams? @params) =>
        Media3Jni.ToFuture(() => Task.FromResult(LibraryResult.OfItem(ToMediaItem(BrowseTree.Root, artwork: null), @params)!));

    public IListenableFuture OnGetChildren(
        MediaLibrarySession? session,
        MediaSession.ControllerInfo? browser,
        string? parentId,
        int page,
        int pageSize,
        LibraryParams? @params) =>
        Media3Jni.ToFuture(async () =>
        {
            var library = await LoadLibraryAsync().ConfigureAwait(false);
            var history = parentId == BrowseTree.RecentId ? await _history.LoadAsync().ConfigureAwait(false) : [];
            var children = BrowseTree.GetChildren(parentId, library, history);
            if (children is null)
            {
                return LibraryResult.OfError(LibraryResult.ResultErrorBadValue)!;
            }

            var items = await ToMediaItemsAsync(BrowseTree.Page(children, page, pageSize)).ConfigureAwait(false);
            return Media3Jni.OfItemList(items, @params);
        });

    public IListenableFuture OnGetItem(MediaLibrarySession? session, MediaSession.ControllerInfo? browser, string? mediaId) =>
        Media3Jni.ToFuture(async () =>
        {
            var library = await LoadLibraryAsync().ConfigureAwait(false);
            var history = await _history.LoadAsync().ConfigureAwait(false);
            if (BrowseTree.GetItem(mediaId, library, history) is not { } node)
            {
                return LibraryResult.OfError(LibraryResult.ResultErrorBadValue)!;
            }

            return LibraryResult.OfItem(ToMediaItem(node, await _artwork.GetAsync(node).ConfigureAwait(false)), null)!;
        });

    public IListenableFuture OnSearch(MediaLibrarySession? session, MediaSession.ControllerInfo? browser, string? query, LibraryParams? @params) =>
        Media3Jni.ToFuture(async () =>
        {
            var library = await LoadLibraryAsync().ConfigureAwait(false);
            var count = BrowseTree.Search(query, library).Count;
            // Auto prosi potem o wyniki przez onGetSearchResult.
            await MainThread.InvokeOnMainThreadAsync(() => session!.NotifySearchResultChanged(browser!, query ?? string.Empty, count, @params))
                .ConfigureAwait(false);
            return LibraryResult.OfVoid(@params)!;
        });

    public IListenableFuture OnGetSearchResult(
        MediaLibrarySession? session,
        MediaSession.ControllerInfo? browser,
        string? query,
        int page,
        int pageSize,
        LibraryParams? @params) =>
        Media3Jni.ToFuture(async () =>
        {
            var library = await LoadLibraryAsync().ConfigureAwait(false);
            var items = await ToMediaItemsAsync(BrowseTree.Page(BrowseTree.Search(query, library), page, pageSize)).ConfigureAwait(false);
            return Media3Jni.OfItemList(items, @params);
        });

    /// <summary>
    /// Wybór w aucie albo polecenie głosowe: auto podaje sam identyfikator węzła (albo zapytanie) bez adresu
    /// pliku. Kolejkę buduje kontroler; Media3 ustawia zwrócone elementy w odtwarzaczu i zaczyna grać.
    /// </summary>
    public IListenableFuture OnSetMediaItems(
        MediaSession? mediaSession,
        MediaSession.ControllerInfo? controller,
        IList<MediaItem>? mediaItems,
        int startIndex,
        long startPositionMs)
    {
        var first = mediaItems is { Count: > 0 } ? mediaItems[Math.Clamp(startIndex, 0, mediaItems.Count - 1)] : null;
        var mediaId = first?.MediaId;
        var searchQuery = first is null ? null : Media3Jni.RequestMetadataOf(first)?.SearchQuery;
        Android.Util.Log.Info(LogTag, $"Auto playback request: id=\"{mediaId}\" query=\"{searchQuery}\" items={mediaItems?.Count ?? 0}");
        return Media3Jni.ToFuture(async () =>
        {
            var library = await LoadLibraryAsync().ConfigureAwait(false);
            var request = string.IsNullOrEmpty(mediaId)
                ? BrowseTree.ResolveSearchPlay(searchQuery, library)
                : BrowseTree.ResolvePlay(mediaId, library);
            if (request is null)
            {
                throw new InvalidOperationException($"Nothing playable found for \"{mediaId ?? searchQuery}\".");
            }

            var queue = await MainThread.InvokeOnMainThreadAsync(() => _controller.AdoptBrowserPlay(request)).ConfigureAwait(false)
                ?? throw new InvalidOperationException(Player.NoPlayableFilesOnPhone);

            Android.Util.Log.Info(LogTag, $"Auto queue: {queue.Items.Count} tracks, start {queue.StartIndex}");
            _ = RecordAndRefreshRecentAsync(request, mediaSession as MediaLibrarySession, library);
            return Media3Jni.ItemsWithStartPosition(queue.Items, queue.StartIndex, C.TimeUnset);
        });
    }

    private async Task RecordAndRefreshRecentAsync(BrowsePlayRequest request, MediaLibrarySession? session, PlayerLibrary library)
    {
        await _controller.RecordBrowserPlayAsync(request).ConfigureAwait(false);
        if (session is null)
        {
            return;
        }

        try
        {
            var history = await _history.LoadAsync().ConfigureAwait(false);
            var count = BrowseTree.GetChildren(BrowseTree.RecentId, library, history)!.Count;
            await MainThread.InvokeOnMainThreadAsync(() => session.NotifyChildrenChanged(BrowseTree.RecentId, count, null))
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Android.Util.Log.Warn(LogTag, $"Refresh of Recently played failed: {ex.Message}");
        }
    }

    private Task<PlayerLibrary> LoadLibraryAsync()
    {
        lock (_cacheLock)
        {
            var now = DateTime.UtcNow;
            if (_library is null || _library.IsFaulted || now - _libraryLoadedUtc > LibraryCacheTime)
            {
                _library = _controller.LoadLibraryAsync();
                _libraryLoadedUtc = now;
            }

            return _library;
        }
    }

    private async Task<IReadOnlyList<MediaItem>> ToMediaItemsAsync(IReadOnlyList<BrowseNode> nodes)
    {
        var items = new MediaItem[nodes.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, nodes.Count),
            new ParallelOptions { MaxDegreeOfParallelism = 4 },
            async (i, ct) => items[i] = ToMediaItem(nodes[i], await _artwork.GetAsync(nodes[i], ct).ConfigureAwait(false)))
            .ConfigureAwait(false);
        return items;
    }

    private static MediaItem ToMediaItem(BrowseNode node, byte[]? artwork)
    {
        var mediaType = node.Kind switch
        {
            BrowseNodeKind.Track => Media3MediaMetadata.MediaTypeMusic,
            BrowseNodeKind.Playlist => Media3MediaMetadata.MediaTypePlaylist,
            BrowseNodeKind.Folder when node.MediaId == BrowseTree.PlaylistsId => Media3MediaMetadata.MediaTypeFolderPlaylists,
            _ => Media3MediaMetadata.MediaTypeFolderMixed
        };

        var metadata = new Media3MediaMetadata.Builder()
            .SetTitle(node.Title)!
            .SetSubtitle(node.Subtitle)!
            .SetIsBrowsable(Java.Lang.Boolean.ValueOf(node.IsBrowsable))!
            .SetIsPlayable(Java.Lang.Boolean.ValueOf(node.IsPlayable))!
            .SetMediaType(Java.Lang.Integer.ValueOf(mediaType))!;
        if (node.Track is { } track)
        {
            metadata.SetArtist(track.ArtistsDisplay);
        }

        if (artwork is { Length: > 0 })
        {
            metadata.SetArtworkData(artwork, Java.Lang.Integer.ValueOf(Media3MediaMetadata.PictureTypeFrontCover));
        }

        return new MediaItem.Builder()
            .SetMediaId(node.MediaId)!
            .SetMediaMetadata(metadata.Build()!)!
            .Build()!;
    }
}
