using System.Collections.ObjectModel;
using MusicSync.AndroidApp.Services.Player;

using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;

namespace MusicSync.AndroidApp.ViewModels;

public enum PlayerHomeFilter
{
    Playlists,
    Tracks
}

/// <summary>
/// View-model zakładki „Odtwarzacz”: powitanie, filtry, siatka kafelków, „Ostatnio odtwarzane”
/// i „Twoje playlisty”. Bez MAUI; biblioteka, historia i odtwarzacz wchodzą przez interfejsy.
/// </summary>
public sealed class PlayerHomeViewModel : PlayerObservable
{
    /// <summary>Liczba kafelków w siatce 2×3.</summary>
    public const int TileCount = 6;

    private readonly IPlayerLibraryProvider _libraryProvider;
    private readonly IPlaybackController _controller;
    private readonly IPlaybackHistoryStore _history;
    private readonly IPlayerNavigator _navigator;
    private readonly PlayerCovers _covers;
    private readonly TimeProvider _time;
    private readonly Action<Action> _dispatch;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    private PlayerHomeFilter _filter = PlayerHomeFilter.Playlists;
    private PlayerLibrary? _library;
    private string _greeting;
    private string _statusMessage = string.Empty;
    private bool _isLoaded;

    public PlayerHomeViewModel(
        IPlayerLibraryProvider libraryProvider,
        IPlaybackController controller,
        IPlaybackHistoryStore history,
        IPlayerNavigator navigator,
        PlayerCovers covers,
        TimeProvider? timeProvider = null,
        Action<Action>? dispatch = null)
    {
        _libraryProvider = libraryProvider ?? throw new ArgumentNullException(nameof(libraryProvider));
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _navigator = navigator ?? throw new ArgumentNullException(nameof(navigator));
        _covers = covers ?? throw new ArgumentNullException(nameof(covers));
        _time = timeProvider ?? TimeProvider.System;
        _dispatch = dispatch ?? (action => action());
        _greeting = PlayerFormat.Greeting(_time.GetLocalNow().Hour);
    }

    public string Greeting
    {
        get => _greeting;
        private set => SetProperty(ref _greeting, value);
    }

    public PlayerHomeFilter Filter
    {
        get => _filter;
        private set
        {
            if (SetProperty(ref _filter, value))
            {
                Raise(nameof(IsPlaylistsFilter));
                Raise(nameof(IsTracksFilter));
                RebuildTracks();
            }
        }
    }

    public bool IsPlaylistsFilter => _filter == PlayerHomeFilter.Playlists;

    public bool IsTracksFilter => _filter == PlayerHomeFilter.Tracks;

    /// <summary>Siatka 2×N: „Wszystkie utwory” i ostatnio odtwarzane playlisty.</summary>
    public ObservableCollection<PlayerPlaylistItem> Tiles { get; } = [];

    public ObservableCollection<PlayerRecentItem> Recent { get; } = [];

    /// <summary>Lista „Twoje playlisty” (bez wirtualnej „Wszystkie utwory”).</summary>
    public ObservableCollection<PlayerPlaylistItem> Playlists { get; } = [];

    /// <summary>Wszystkie utwory biblioteki — widoczne po wybraniu filtra „Utwory”.</summary>
    public ObservableCollection<PlayerTrackItem> Tracks { get; } = [];

    public bool HasRecent => Recent.Count > 0;

    public bool HasPlaylists => Playlists.Count > 0;

    /// <summary>Biblioteka jest wczytana i nie ma w niej ani playlist, ani utworów.</summary>
    public bool IsEmpty => _isLoaded && Tiles.Count == 0 && Playlists.Count == 0;

    public bool HasContent => _isLoaded && !IsEmpty;

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                Raise(nameof(HasStatusMessage));
            }
        }
    }

    public bool HasStatusMessage => _statusMessage.Length > 0;

    /// <summary>Wczytuje bibliotekę i historię od nowa (start ekranu, powrót do zakładki, po aktualizacji playlist).</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var library = await _libraryProvider.LoadAsync(cancellationToken).ConfigureAwait(false);
            var history = await _history.LoadAsync(cancellationToken).ConfigureAwait(false);
            _dispatch(() => Apply(library, history));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _dispatch(() => StatusMessage = Text.Format(Player.LibraryLoadFailed, ex.Message));
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public void SetFilter(PlayerHomeFilter filter) => Filter = filter;

    public Task OpenSearchAsync() => _navigator.OpenSearchAsync();

    public Task OpenPlaylistAsync(PlayerPlaylistItem item) => _navigator.OpenPlaylistAsync(item.Playlist.Id);

    /// <summary>Dotknięcie kafelka lub okładki z „Ostatnio odtwarzane”: gra playlistę od początku.</summary>
    public async Task PlayPlaylistAsync(PlayerPlaylist playlist)
    {
        ArgumentNullException.ThrowIfNull(playlist);
        if (playlist.PlayableTrackCount == 0)
        {
            StatusMessage = Player.NoPlayableFilesInPlaylist;
            return;
        }

        StatusMessage = string.Empty;
        await _controller.PlayPlaylistAsync(playlist).ConfigureAwait(false);
        await RefreshHistoryAsync().ConfigureAwait(false);
    }

    public Task PlayTileAsync(PlayerPlaylistItem item) => PlayPlaylistAsync(item.Playlist);

    public async Task PlayRecentAsync(PlayerRecentItem item)
    {
        if (item.Playlist is not null)
        {
            await PlayPlaylistAsync(item.Playlist).ConfigureAwait(false);
        }
        else if (item.Track is not null)
        {
            await PlayTrackAsync(item.Track).ConfigureAwait(false);
        }
    }

    /// <summary>Dotknięcie utworu z listy „Utwory”: gra go w kolejce z całej biblioteki.</summary>
    public async Task PlayTrackItemAsync(PlayerTrackItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_library is null)
        {
            await PlayTrackAsync(item.Track).ConfigureAwait(false);
            return;
        }

        StatusMessage = string.Empty;
        await _controller.PlayPlaylistAsync(_library.AllTracks, item.Track.TrackId).ConfigureAwait(false);
        await RefreshHistoryAsync().ConfigureAwait(false);
    }

    private async Task PlayTrackAsync(PlayerTrack track)
    {
        if (!track.IsPlayable)
        {
            StatusMessage = Player.TrackFileMissing;
            return;
        }

        StatusMessage = string.Empty;
        await _controller.PlayTrackAsync(track).ConfigureAwait(false);
        await RefreshHistoryAsync().ConfigureAwait(false);
    }

    private async Task RefreshHistoryAsync()
    {
        try
        {
            var history = await _history.LoadAsync().ConfigureAwait(false);
            _dispatch(() =>
            {
                if (_library is not null)
                {
                    Apply(_library, history);
                }
            });
        }
        catch (Exception)
        {
            // Historia jest dodatkiem: błąd odczytu nie przerywa grania.
        }
    }

    private void Apply(PlayerLibrary library, IReadOnlyList<PlaybackHistoryEntry> history)
    {
        _library = library;
        _isLoaded = true;
        StatusMessage = string.Empty;
        Greeting = PlayerFormat.Greeting(_time.GetLocalNow().Hour);

        var recentPlaylistIds = new List<PlayerPlaylist>();
        var recent = new List<PlayerRecentItem>();
        foreach (var entry in history)
        {
            if (entry.Kind == PlaybackHistoryItemKind.Playlist)
            {
                var playlist = library.FindPlaylist(entry.ItemId);
                if (playlist is null)
                {
                    continue;
                }

                recent.Add(new PlayerRecentItem(playlist, null, _covers.ForPlaylist(playlist)));
                if (!playlist.IsAllTracks && !recentPlaylistIds.Contains(playlist))
                {
                    recentPlaylistIds.Add(playlist);
                }
            }
            else
            {
                var track = library.FindTrack(entry.ItemId);
                if (track is not null)
                {
                    recent.Add(new PlayerRecentItem(null, track, _covers.ForTrack(track)));
                }
            }
        }

        var sortedPlaylists = library.Playlists
            .OrderBy(p => p.Name, PlayerLibrary.PolishIgnoreCaseComparer)
            .ThenBy(p => p.Id, StringComparer.Ordinal)
            .ToList();

        var tiles = new List<PlayerPlaylistItem>();
        if (library.AllTracks.TrackCount > 0)
        {
            tiles.Add(ToItem(library.AllTracks));
        }

        foreach (var playlist in recentPlaylistIds.Concat(sortedPlaylists).Distinct())
        {
            if (tiles.Count >= TileCount)
            {
                break;
            }

            tiles.Add(ToItem(playlist));
        }

        Replace(Tiles, tiles);
        Replace(Recent, recent);
        Replace(Playlists, sortedPlaylists.Select(ToItem));
        RebuildTracks();

        Raise(nameof(HasRecent));
        Raise(nameof(HasPlaylists));
        Raise(nameof(IsEmpty));
        Raise(nameof(HasContent));
    }

    private void RebuildTracks()
    {
        if (_library is null || _filter != PlayerHomeFilter.Tracks)
        {
            Tracks.Clear();
            return;
        }

        Replace(Tracks, _library.AllTracks.Tracks
            .Where(t => t.IsPlayable)
            .Select(t => new PlayerTrackItem(t, _covers.ForTrack(t))));
    }

    private PlayerPlaylistItem ToItem(PlayerPlaylist playlist) => new(playlist, _covers.ForPlaylist(playlist));

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }
}
