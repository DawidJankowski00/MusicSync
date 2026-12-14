using System.Collections.ObjectModel;
using MusicSync.AndroidApp.Services.Player;

using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;

namespace MusicSync.AndroidApp.ViewModels;

/// <summary>
/// View-model widoku playlisty: okładka, nazwa, liczba i czas utworów, przyciski Odtwarzaj / Losowo
/// oraz lista utworów z wyróżnieniem granego. Wyróżnienie śledzi stan odtwarzacza (Attach/Detach).
/// </summary>
public sealed class PlaylistDetailViewModel : PlayerObservable
{
    private readonly IPlayerLibraryProvider _libraryProvider;
    private readonly IPlaybackController _controller;
    private readonly PlayerCovers _covers;
    private readonly Action<Action> _dispatch;

    private PlayerPlaylist? _playlist;
    private CoverArtViewModel? _cover;
    private string _title = string.Empty;
    private string _subtitle = string.Empty;
    private bool _isFound;
    private bool _isLoaded;
    private string _statusMessage = string.Empty;

    public PlaylistDetailViewModel(
        IPlayerLibraryProvider libraryProvider,
        IPlaybackController controller,
        PlayerCovers covers,
        Action<Action>? dispatch = null)
    {
        _libraryProvider = libraryProvider ?? throw new ArgumentNullException(nameof(libraryProvider));
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _covers = covers ?? throw new ArgumentNullException(nameof(covers));
        _dispatch = dispatch ?? (action => action());
    }

    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    /// <summary>„12 utworów · 45 min”.</summary>
    public string Subtitle
    {
        get => _subtitle;
        private set => SetProperty(ref _subtitle, value);
    }

    public CoverArtViewModel? Cover
    {
        get => _cover;
        private set => SetProperty(ref _cover, value);
    }

    public ObservableCollection<PlayerTrackItem> Tracks { get; } = [];

    public bool IsFound
    {
        get => _isFound;
        private set
        {
            if (SetProperty(ref _isFound, value))
            {
                Raise(nameof(IsNotFound));
            }
        }
    }

    /// <summary>Wczytano bibliotekę, ale playlisty w niej nie ma (np. usunięta).</summary>
    public bool IsNotFound => _isLoaded && !_isFound;

    public bool CanPlay => _playlist is { PlayableTrackCount: > 0 };

    /// <summary>Synced playlist shown (not "All tracks"), so it can be deleted.</summary>
    public bool CanDelete => _playlist is { IsAllTracks: false };

    /// <summary>Index URL of the shown playlist (its id), used to delete it.</summary>
    public string? PlaylistUrl => _playlist?.Url;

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

    public async Task LoadAsync(string? playlistId, CancellationToken cancellationToken = default)
    {
        try
        {
            var library = await _libraryProvider.LoadAsync(cancellationToken).ConfigureAwait(false);
            var playlist = library.FindPlaylist(playlistId);
            _dispatch(() => Apply(playlist));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _dispatch(() => StatusMessage = Text.Format(Player.PlaylistLoadFailed, ex.Message));
        }
    }

    /// <summary>Zaczyna śledzić odtwarzacz (wyróżnienie granego utworu).</summary>
    public void Attach()
    {
        _controller.StatusChanged -= OnStatusChanged;
        _controller.StatusChanged += OnStatusChanged;
        MarkCurrent(_controller.Status);
    }

    public void Detach() => _controller.StatusChanged -= OnStatusChanged;

    /// <summary>„Odtwarzaj”: gra playlistę po kolei, od pierwszego utworu.</summary>
    public Task PlayAsync() => StartAsync(shuffle: false);

    /// <summary>„Losowo”: gra playlistę w losowej kolejności.</summary>
    public Task ShuffleAsync() => StartAsync(shuffle: true);

    /// <summary>Dotknięcie utworu: gra playlistę od tego utworu (zachowuje bieżący tryb losowy).</summary>
    public async Task PlayTrackAsync(PlayerTrackItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_playlist is null)
        {
            return;
        }

        if (!item.IsPlayable)
        {
            StatusMessage = Player.TrackFileMissing;
            return;
        }

        StatusMessage = string.Empty;
        await _controller.PlayPlaylistAsync(_playlist, item.Track.TrackId).ConfigureAwait(false);
    }

    private async Task StartAsync(bool shuffle)
    {
        if (_playlist is null)
        {
            return;
        }

        if (_playlist.PlayableTrackCount == 0)
        {
            StatusMessage = Player.NoPlayableFilesInPlaylist;
            return;
        }

        StatusMessage = string.Empty;
        await _controller.SetShuffleAsync(shuffle).ConfigureAwait(false);
        await _controller.PlayPlaylistAsync(_playlist).ConfigureAwait(false);
    }

    private void Apply(PlayerPlaylist? playlist)
    {
        _playlist = playlist;
        _isLoaded = true;
        Tracks.Clear();

        if (playlist is null)
        {
            Title = string.Empty;
            Subtitle = string.Empty;
            Cover = null;
            IsFound = false;
            Raise(nameof(IsNotFound));
            Raise(nameof(CanPlay));
            Raise(nameof(CanDelete));
            return;
        }

        Title = playlist.Name;
        var duration = PlayerFormat.TotalDuration(playlist.TotalDuration);
        var count = PlayerFormat.TrackCount(playlist.PlayableTrackCount);
        Subtitle = duration.Length == 0 ? count : $"{count} · {duration}";
        Cover = _covers.ForPlaylist(playlist);
        foreach (var track in playlist.Tracks.Where(t => t.IsPlayable))
        {
            Tracks.Add(new PlayerTrackItem(track, _covers.ForTrack(track)));
        }

        IsFound = true;
        Raise(nameof(IsNotFound));
        Raise(nameof(CanPlay));
        Raise(nameof(CanDelete));
        MarkCurrent(_controller.Status);
    }

    private void OnStatusChanged(object? sender, PlaybackStatus status) => _dispatch(() => MarkCurrent(status));

    private void MarkCurrent(PlaybackStatus status)
    {
        var currentId = status.CurrentTrack?.TrackId;
        var sourceMatches = _playlist is not null &&
            (status.SourcePlaylistId is null ||
             string.Equals(status.SourcePlaylistId, _playlist.Id, StringComparison.Ordinal));

        foreach (var item in Tracks)
        {
            item.IsCurrent = sourceMatches && currentId is not null &&
                string.Equals(item.Track.TrackId, currentId, StringComparison.Ordinal);
        }
    }
}
