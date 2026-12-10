using MusicSync.AndroidApp.Services.Player;

using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;

namespace MusicSync.AndroidApp.ViewModels;

/// <summary>
/// View-model pełnego ekranu odtwarzanego utworu: nazwa źródła (playlisty), okładka,
/// pasek postępu z przewijaniem, przyciski losowo / poprzedni / pauza / następny / powtarzaj,
/// przejście do kolejki oraz miejsce na wybór wyjścia dźwięku (MS-46).
/// </summary>
public sealed class NowPlayingViewModel : PlayerObservable
{
    private readonly IPlaybackController _controller;
    private readonly PlayerCovers _covers;
    private readonly IPlayerLibraryProvider? _libraryProvider;
    private readonly Action<Action> _dispatch;
    private readonly IAudioOutputController? _audioOutput;

    private IReadOnlyDictionary<string, string>? _playlistNames;
    private string? _trackId;
    private TimeSpan? _duration;
    private bool _isDragging;

    private bool _hasTrack;
    private string _sourceLabel = string.Empty;
    private string _title = string.Empty;
    private string _artists = string.Empty;
    private CoverArtViewModel? _cover;
    private bool _isPlaying;
    private bool _isShuffle;
    private PlaybackRepeatMode _repeatMode = PlaybackRepeatMode.Off;
    private double _progress;
    private string _positionText = "0:00";
    private string _durationText = "--:--";
    private bool _canSeek;
    private string _errorMessage = string.Empty;
    private string _queueButtonText = Player.QueueTitle;
    private string _audioOutputName = AudioOutputState.DefaultSpeaker.Name;
    private AudioOutputKind _audioOutputKind = AudioOutputKind.Speaker;
    private bool _isExternalAudioOutput;

    public NowPlayingViewModel(
        IPlaybackController controller,
        PlayerCovers covers,
        IPlayerLibraryProvider? libraryProvider = null,
        Action<Action>? dispatch = null,
        IAudioOutputController? audioOutput = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _covers = covers ?? throw new ArgumentNullException(nameof(covers));
        _libraryProvider = libraryProvider;
        _dispatch = dispatch ?? (action => action());
        _audioOutput = audioOutput;
    }

    public bool HasTrack
    {
        get => _hasTrack;
        private set => SetProperty(ref _hasTrack, value);
    }

    public string SourceLabel
    {
        get => _sourceLabel;
        private set
        {
            if (SetProperty(ref _sourceLabel, value))
            {
                Raise(nameof(HasSourceLabel));
            }
        }
    }

    public bool HasSourceLabel => _sourceLabel.Length > 0;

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

    public CoverArtViewModel? Cover
    {
        get => _cover;
        private set => SetProperty(ref _cover, value);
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

    public string PlayPauseGlyph => _isPlaying ? "\u275A\u275A" : "\u25B6\uFE0E";

    public string PlayPauseDescription => _isPlaying ? Player.PauseAction : Player.ResumeAction;

    public bool IsShuffle
    {
        get => _isShuffle;
        private set
        {
            if (SetProperty(ref _isShuffle, value))
            {
                Raise(nameof(ShuffleDescription));
            }
        }
    }

    public string ShuffleDescription => _isShuffle ? Player.ShuffleOn : Player.ShuffleOff;

    public PlaybackRepeatMode RepeatMode
    {
        get => _repeatMode;
        private set
        {
            if (SetProperty(ref _repeatMode, value))
            {
                Raise(nameof(IsRepeatActive));
                Raise(nameof(IsRepeatTrack));
                Raise(nameof(RepeatGlyph));
                Raise(nameof(RepeatDescription));
            }
        }
    }

    public bool IsRepeatActive => _repeatMode != PlaybackRepeatMode.Off;

    public bool IsRepeatTrack => _repeatMode == PlaybackRepeatMode.Track;

    public string RepeatGlyph => _repeatMode == PlaybackRepeatMode.Track ? "\u21BB1" : "\u21BB";

    public string RepeatDescription => _repeatMode switch
    {
        PlaybackRepeatMode.Playlist => Player.RepeatPlaylist,
        PlaybackRepeatMode.Track => Player.RepeatTrack,
        _ => Player.RepeatOff
    };

    public double Progress
    {
        get => _progress;
        private set => SetProperty(ref _progress, value);
    }

    public string PositionText
    {
        get => _positionText;
        private set => SetProperty(ref _positionText, value);
    }

    public string DurationText
    {
        get => _durationText;
        private set => SetProperty(ref _durationText, value);
    }

    public bool CanSeek
    {
        get => _canSeek;
        private set => SetProperty(ref _canSeek, value);
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                Raise(nameof(HasError));
            }
        }
    }

    public bool HasError => _errorMessage.Length > 0;

    /// <summary>Nazwa bieżącego wyjścia dźwięku (MS-46).</summary>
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

    public string QueueButtonText
    {
        get => _queueButtonText;
        private set => SetProperty(ref _queueButtonText, value);
    }

    /// <summary>Formatuje pozycję czasu utworu jako <c>m:ss</c>; ujemne wartości traktuje jako <c>0:00</c>.</summary>
    public static string FormatTime(TimeSpan value)
    {
        var clamped = value < TimeSpan.Zero ? TimeSpan.Zero : value;
        return $"{(int)clamped.TotalMinutes}:{clamped.Seconds:00}";
    }

    /// <summary>Formatuje całkowity czas utworu lub zwraca <c>--:--</c>, gdy czas jest nieznany.</summary>
    public static string FormatDuration(TimeSpan? duration) =>
        duration is { } value && value > TimeSpan.Zero ? FormatTime(value) : "--:--";

    /// <summary>Przejście cykliczne: Wyłączone → Powtarzaj playlistę → Powtarzaj utwór → Wyłączone.</summary>
    public static PlaybackRepeatMode NextRepeatMode(PlaybackRepeatMode current) => current switch
    {
        PlaybackRepeatMode.Off => PlaybackRepeatMode.Playlist,
        PlaybackRepeatMode.Playlist => PlaybackRepeatMode.Track,
        _ => PlaybackRepeatMode.Off
    };

    public void Attach()
    {
        _controller.StatusChanged -= OnStatusChanged;
        _controller.StatusChanged += OnStatusChanged;
        Apply(_controller.Status);

        if (_audioOutput is not null)
        {
            _audioOutput.StateChanged -= OnAudioOutputChanged;
            _audioOutput.StateChanged += OnAudioOutputChanged;
            _audioOutput.Refresh();
            ApplyAudioOutput(_audioOutput.State);
        }

        if (_libraryProvider is not null && _playlistNames is null)
        {
            _ = LoadPlaylistNamesAsync();
        }
    }

    public void Detach()
    {
        _controller.StatusChanged -= OnStatusChanged;
        if (_audioOutput is not null)
        {
            _audioOutput.StateChanged -= OnAudioOutputChanged;
        }

        _isDragging = false;
    }

    public Task TogglePlayPauseAsync() => _controller.TogglePlayPauseAsync();

    public Task NextAsync() => _controller.NextAsync();

    public Task PreviousAsync() => _controller.PreviousAsync();

    public Task ToggleShuffleAsync() => _controller.SetShuffleAsync(!IsShuffle);

    public Task CycleRepeatAsync() => _controller.SetRepeatAsync(NextRepeatMode(RepeatMode));

    public void BeginSeek() => _isDragging = true;

    public void PreviewSeek(double fraction)
    {
        var clamped = Math.Clamp(fraction, 0d, 1d);
        Progress = clamped;
        if (_duration is { } duration && duration > TimeSpan.Zero)
        {
            PositionText = FormatTime(TimeSpan.FromMilliseconds(Math.Round(duration.TotalMilliseconds * clamped)));
        }
        else
        {
            PositionText = "0:00";
        }
    }

    public async Task CommitSeekAsync(double fraction)
    {
        _isDragging = false;
        if (_duration is not { } duration || duration <= TimeSpan.Zero)
        {
            return;
        }

        var clamped = Math.Clamp(fraction, 0d, 1d);
        var target = TimeSpan.FromMilliseconds(Math.Round(duration.TotalMilliseconds * clamped));
        Progress = clamped;
        PositionText = FormatTime(target);
        await _controller.SeekAsync(target).ConfigureAwait(false);
    }

    private async Task LoadPlaylistNamesAsync()
    {
        try
        {
            var library = await _libraryProvider!.LoadAsync().ConfigureAwait(false);
            var map = library.Playlists.ToDictionary(p => p.Id, p => p.Name, StringComparer.Ordinal);
            _dispatch(() =>
            {
                _playlistNames = map;
                SourceLabel = FormatSourceLabel(_controller.Status);
            });
        }
        catch (Exception)
        {
            // Nazwa playlisty jest opcjonalnym opisem nagłówka; brak biblioteki nie blokuje odtwarzania.
        }
    }

    private void OnStatusChanged(object? sender, PlaybackStatus status) => _dispatch(() => Apply(status));

    private void OnAudioOutputChanged(object? sender, AudioOutputState state) => _dispatch(() => ApplyAudioOutput(state));

    private void ApplyAudioOutput(AudioOutputState state)
    {
        AudioOutputName = state.CurrentDevice.Name;
        AudioOutputKind = state.CurrentDevice.Kind;
        IsExternalAudioOutput = state.IsExternalOutput;
    }

    private void Apply(PlaybackStatus status)
    {
        var track = status.CurrentTrack;
        HasTrack = track is not null;
        QueueButtonText = status.Queue.Count > 0 ? Text.Format(Player.QueueButtonCount, status.Queue.Count) : Player.QueueTitle;
        IsShuffle = status.Shuffle;
        RepeatMode = status.Repeat;
        ErrorMessage = status.ErrorMessage ?? string.Empty;

        if (track is null)
        {
            _trackId = null;
            _duration = null;
            Title = Player.NothingPlaying;
            Artists = string.Empty;
            Cover = null;
            SourceLabel = string.Empty;
            IsPlaying = false;
            CanSeek = false;
            if (!_isDragging)
            {
                Progress = 0;
                PositionText = "0:00";
            }
            DurationText = "--:--";
            return;
        }

        if (!string.Equals(_trackId, track.TrackId, StringComparison.Ordinal))
        {
            _trackId = track.TrackId;
            Cover = _covers.ForTrack(track);
        }

        Title = track.Title;
        Artists = track.ArtistsDisplay;
        SourceLabel = FormatSourceLabel(status);
        IsPlaying = status.IsPlaying;
        _duration = status.Duration is { } d && d > TimeSpan.Zero ? d : null;
        CanSeek = _duration is not null;
        DurationText = FormatDuration(_duration);

        if (!_isDragging)
        {
            if (_duration is { } total)
            {
                var clampedPos = status.Position < TimeSpan.Zero
                    ? TimeSpan.Zero
                    : status.Position > total ? total : status.Position;
                Progress = Math.Clamp(clampedPos / total, 0d, 1d);
                PositionText = FormatTime(clampedPos);
            }
            else
            {
                Progress = 0d;
                PositionText = FormatTime(status.Position);
            }
        }
    }

    private string FormatSourceLabel(PlaybackStatus status)
    {
        if (status.CurrentTrack is null)
        {
            return string.Empty;
        }

        if (string.IsNullOrWhiteSpace(status.SourcePlaylistId))
        {
            return Player.SourcePlayingTrack;
        }

        if (string.Equals(status.SourcePlaylistId, PlayerLibrary.AllTracksPlaylistId, StringComparison.Ordinal))
        {
            return Text.Format(Player.SourcePlayingFrom, PlayerLibrary.AllTracksPlaylistName);
        }

        if (_playlistNames is not null &&
            _playlistNames.TryGetValue(status.SourcePlaylistId, out var name) &&
            !string.IsNullOrWhiteSpace(name))
        {
            return Text.Format(Player.SourcePlayingFromPlaylistNamed, name);
        }

        return Player.SourcePlayingFromPlaylist;
    }
}
