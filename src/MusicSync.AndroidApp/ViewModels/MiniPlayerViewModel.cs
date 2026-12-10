using MusicSync.AndroidApp.Services.Player;

using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;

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
    private readonly IAudioOutputController? _audioOutput;

    private string? _trackId;
    private bool _isVisible;
    private string _title = string.Empty;
    private string _artists = string.Empty;
    private bool _isPlaying;
    private double _progress;
    private CoverArtViewModel? _cover;
    private string _audioOutputName = AudioOutputState.DefaultSpeaker.Name;
    private AudioOutputKind _audioOutputKind = AudioOutputKind.Speaker;
    private bool _isExternalAudioOutput;

    public MiniPlayerViewModel(
        IPlaybackController controller,
        IPlayerNavigator navigator,
        PlayerCovers covers,
        Action<Action>? dispatch = null,
        IAudioOutputController? audioOutput = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _navigator = navigator ?? throw new ArgumentNullException(nameof(navigator));
        _covers = covers ?? throw new ArgumentNullException(nameof(covers));
        _dispatch = dispatch ?? (action => action());
        _audioOutput = audioOutput;

        Apply(_controller.Status);
        _controller.StatusChanged += (_, status) => _dispatch(() => Apply(status));
        if (_audioOutput is not null)
        {
            ApplyAudioOutput(_audioOutput.State);
            _audioOutput.StateChanged += (_, state) => _dispatch(() => ApplyAudioOutput(state));
        }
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

    public string PlayPauseDescription => _isPlaying ? Player.PauseAction : Player.ResumeAction;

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

    public string AudioOutputName
    {
        get => _audioOutputName;
        private set
        {
            if (SetProperty(ref _audioOutputName, value))
            {
                Raise(nameof(AudioOutputDescription));
            }
        }
    }

    public AudioOutputKind AudioOutputKind
    {
        get => _audioOutputKind;
        private set => SetProperty(ref _audioOutputKind, value);
    }

    public bool IsExternalAudioOutput
    {
        get => _isExternalAudioOutput;
        private set => SetProperty(ref _isExternalAudioOutput, value);
    }

    public string AudioOutputDescription => Text.Format(Player.AudioOutputDescriptionFormat, AudioOutputName);

    public Task TogglePlayPauseAsync() => _controller.TogglePlayPauseAsync();

    public Task OpenAsync() => _navigator.OpenNowPlayingAsync();

    private void ApplyAudioOutput(AudioOutputState state)
    {
        AudioOutputName = state.CurrentDevice.Name;
        AudioOutputKind = state.CurrentDevice.Kind;
        IsExternalAudioOutput = state.IsExternalOutput;
    }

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
