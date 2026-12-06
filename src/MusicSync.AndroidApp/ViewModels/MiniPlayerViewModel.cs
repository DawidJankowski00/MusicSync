using MusicSync.AndroidApp.Services.Player;

namespace MusicSync.AndroidApp.ViewModels;

/// <summary>
/// View-model paska bieżącego utworu nad zakładkami: okładka, tytuł, wykonawcy, pauza/wznów
/// i cienki pasek postępu. Widoczny tylko, gdy w kolejce jest utwór.
/// </summary>
public sealed class MiniPlayerViewModel : PlayerObservable
{
    private readonly IPlaybackController _controller;
    private readonly IPlayerNavigator _navigator;
    private readonly PlayerCovers _covers;
    private readonly Action<Action> _dispatch;

    private string? _trackId;
    private bool _isVisible;
    private string _title = string.Empty;
    private string _artists = string.Empty;
    private bool _isPlaying;
    private double _progress;
    private CoverArtViewModel? _cover;

    public MiniPlayerViewModel(
        IPlaybackController controller,
        IPlayerNavigator navigator,
        PlayerCovers covers,
        Action<Action>? dispatch = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _navigator = navigator ?? throw new ArgumentNullException(nameof(navigator));
        _covers = covers ?? throw new ArgumentNullException(nameof(covers));
        _dispatch = dispatch ?? (action => action());

        Apply(_controller.Status);
        _controller.StatusChanged += (_, status) => _dispatch(() => Apply(status));
    }

    public bool IsVisible
    {
        get => _isVisible;
        private set => SetProperty(ref _isVisible, value);
    }

    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    public string Artists
    {
        get => _artists;
        private set => SetProperty(ref _artists, value);
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            if (SetProperty(ref _isPlaying, value))
            {
                Raise(nameof(PlayPauseGlyph));
                Raise(nameof(PlayPauseDescription));
            }
        }
    }

    /// <summary>Znak na przycisku: pauza podczas grania, trójkąt gdy wstrzymane.</summary>
    public string PlayPauseGlyph => _isPlaying ? "\u23F8\uFE0E" : "\u25B6\uFE0E";

    public string PlayPauseDescription => _isPlaying ? "Wstrzymaj" : "Wznów";

    /// <summary>Postęp utworu 0–1 (0, gdy czas trwania nieznany).</summary>
    public double Progress
    {
        get => _progress;
        private set => SetProperty(ref _progress, value);
    }

    public CoverArtViewModel? Cover
    {
        get => _cover;
        private set => SetProperty(ref _cover, value);
    }

    public Task TogglePlayPauseAsync() => _controller.TogglePlayPauseAsync();

    public Task OpenAsync() => _navigator.OpenNowPlayingAsync();

    private void Apply(PlaybackStatus status)
    {
        var track = status.CurrentTrack;
        IsVisible = track is not null;
        if (track is null)
        {
            _trackId = null;
            Title = string.Empty;
            Artists = string.Empty;
            Progress = 0;
            IsPlaying = false;
            Cover = null;
            return;
        }

        if (!string.Equals(_trackId, track.TrackId, StringComparison.Ordinal))
        {
            _trackId = track.TrackId;
            Cover = _covers.ForTrack(track);
        }

        Title = track.Title;
        Artists = track.ArtistsDisplay;
        IsPlaying = status.IsPlaying;
        Progress = status.Duration is { } duration && duration > TimeSpan.Zero
            ? Math.Clamp(status.Position / duration, 0d, 1d)
            : 0d;
    }
}
