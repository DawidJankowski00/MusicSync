using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;
using MusicSync.AndroidApp.Services;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.ViewModels;

/// <summary>Platform services needed by the main screen (MAUI on Android; fakes in tests).</summary>
public interface IMainPlatform
{
    /// <summary>Clipboard text or null.</summary>
    Task<string?> ReadClipboardAsync();

    /// <summary>Enables or disables keep-screen-on during transfers.</summary>
    void SetKeepScreenOn(bool keepOn);

    /// <summary>Dispatches an action onto the UI thread (job updates arrive from background threads).</summary>
    void RunOnUiThread(Action action);
}

/// <summary>
/// View-model for the Add playlist screen: link (from Android Share or clipboard), engine choice
/// (Spotify Direct only when advertised by the server), optional folder, job list with progress,
/// and latest status message. Polling, downloading, and saving run in <see cref="SyncOrchestrator"/>.
/// </summary>
public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly ISettingsStore _settings;
    private readonly ISyncApiClient _client;
    private readonly SyncOrchestrator _orchestrator;
    private readonly IShareLinkInbox _inbox;
    private readonly IMainPlatform _platform;
    private readonly PlaylistUpdateService? _playlistUpdates;

    private string _url = string.Empty;
    private bool _isPlaylistLink;
    private string _folderName = string.Empty;
    private bool _useSpotifyDirect;
    private bool _isSpotifyDirectAvailable;
    private bool _isConfigured;
    private bool _isBusy;
    private string _statusMessage = string.Empty;
    private bool _keepScreenOn;

    public MainViewModel(
        ISettingsStore settings,
        ISyncApiClient client,
        SyncOrchestrator orchestrator,
        IShareLinkInbox inbox,
        IMainPlatform platform,
        PlaylistUpdateService? playlistUpdates = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
        _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _playlistUpdates = playlistUpdates;

        _inbox.LinkReceived += OnLinkReceived;
        _orchestrator.Changed += (_, _) => _platform.RunOnUiThread(RefreshJobs);
        if (_playlistUpdates is not null)
        {
            _playlistUpdates.Changed += (_, _) => _platform.RunOnUiThread(RefreshPlaylists);
        }

        RefreshJobs();
        RefreshPlaylists();
    }

    public ObservableCollection<MainJobItem> Jobs { get; } = [];

    /// <summary>Synced (live) playlists from the library index.</summary>
    public ObservableCollection<MainPlaylistItem> Playlists { get; } = [];

    /// <summary>Latest playlist update status message (progress or summary).</summary>
    public string PlaylistStatus { get; private set; } = string.Empty;

    /// <summary>Information about tracks no longer in any playlist (kept in All per Q4).</summary>
    public string UnassignedTracksText { get; private set; } = string.Empty;

    public bool IsUpdatingPlaylists { get; private set; }

    public bool CanUpdatePlaylists => _playlistUpdates is not null && IsConfigured && !IsUpdatingPlaylists;

    /// <summary>Background playlist update task started from the screen (awaited by tests).</summary>
    public Task PlaylistWork { get; private set; } = Task.CompletedTask;

    public string Url
    {
        get => _url;
        set
        {
            if (SetProperty(ref _url, value ?? string.Empty))
            {
                IsPlaylistLink = TryGetPlaylistUrl(_url, out _);
            }
        }
    }

    /// <summary>
    /// Whether the link in the field is a playlist: playlists are always downloaded with spotDL, because only spotDL can
    /// download the tracks chosen by a playlist update, so the screen says that the engine switch does not apply.
    /// </summary>
    public bool IsPlaylistLink
    {
        get => _isPlaylistLink;
        private set => SetProperty(ref _isPlaylistLink, value);
    }

    public string FolderName
    {
        get => _folderName;
        set => SetProperty(ref _folderName, value ?? string.Empty);
    }

    /// <summary>Engine 2 instead of default spotDL; cannot be enabled when the server does not offer it.</summary>
    public bool UseSpotifyDirect
    {
        get => _useSpotifyDirect;
        set => SetProperty(ref _useSpotifyDirect, value && _isSpotifyDirectAvailable);
    }

    public bool IsSpotifyDirectAvailable
    {
        get => _isSpotifyDirectAvailable;
        private set
        {
            if (SetProperty(ref _isSpotifyDirectAvailable, value) && !value)
            {
                UseSpotifyDirect = false;
            }
        }
    }

    /// <summary>Whether the server address and API key are configured in Settings.</summary>
    public bool IsConfigured
    {
        get => _isConfigured;
        private set
        {
            if (SetProperty(ref _isConfigured, value))
            {
                OnPropertyChanged(nameof(CanSubmit));
                OnPropertyChanged(nameof(CanUpdatePlaylists));
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanSubmit));
            }
        }
    }

    public bool CanSubmit => IsConfigured && !IsBusy;

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Called each time the screen appears: loads settings (which may have changed on the Settings tab),
    /// checks available engines, and consumes a pending Share link if any.
    /// </summary>
    public async Task OnAppearingAsync(CancellationToken cancellationToken = default)
    {
        if (_inbox.ConsumePendingUrl() is { } pending)
        {
            Url = pending;
        }

        if (_playlistUpdates is { NeedsMigration: true, IsRunning: false })
        {
            // First show after app launch: migrate old playlist folders into All (no PC needed).
            // Runs in background; list and status refresh via the Changed event.
            StartPlaylistWork(token => _playlistUpdates.MigrateLegacyFoldersAsync(token));
        }
        else if (_playlistUpdates is { IsRunning: false })
        {
            // The playlist list is local (library index), so show it even without PC connectivity.
            await _playlistUpdates.LoadAsync(cancellationToken);
        }

        SettingsValues values;
        try
        {
            values = await _settings.LoadAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            IsConfigured = false;
            StatusMessage = Text.Format(Sync.SettingsLoadFailed, ex.Message);
            return;
        }

        if (!SettingsUrlValidator.TryNormalizeServerUrl(values.ServerUrl, out var serverUrl, out _) ||
            string.IsNullOrWhiteSpace(values.ApiKey))
        {
            IsConfigured = false;
            IsSpotifyDirectAvailable = false;
            StatusMessage = Sync.ConfigureServerFirst;
            return;
        }

        _client.Configure(serverUrl, values.ApiKey);
        IsConfigured = true;
        if (_orchestrator.HasActiveJobs)
        {
            // Active jobs (e.g. after editing the server address in Settings): resume polling loop.
            _ = _orchestrator.EnsurePolling();
        }

        try
        {
            var health = await _client.GetHealthAsync(cancellationToken);
            IsSpotifyDirectAvailable = health.SpotifyDirectAvailable;
            StatusMessage = health.SpotDlAvailable || health.SpotifyDirectAvailable
                ? string.Empty
                : Sync.PcServerNoEngineReady;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Without health we do not know if Spotify Direct works; fall back to spotDL and still allow submitting.
            IsSpotifyDirectAvailable = false;
            StatusMessage = Text.Format(Sync.PcServerConnectFailed, ex.Message);
        }
    }

    /// <summary>Pastes a Spotify link from the clipboard (text may contain more than the link itself).</summary>
    public async Task PasteFromClipboardAsync()
    {
        string? text;
        try
        {
            text = await _platform.ReadClipboardAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = Text.Format(Sync.ClipboardReadFailed, ex.Message);
            return;
        }

        if (ShareLinkParser.TryExtractSpotifyUrl(text, out var url))
        {
            Url = url;
            StatusMessage = string.Empty;
        }
        else
        {
            StatusMessage = Sync.ClipboardNoSpotifyLink;
        }
    }

    private bool TryGetPlaylistUrl(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? playlistUrl) =>
        ShareLinkParser.TryExtractSpotifyUrl(text, out playlistUrl) &&
        _playlistUpdates is not null &&
        PlaylistUpdateService.IsPlaylistUrl(playlistUrl);

    /// <summary>Submits a job on the PC and starts status polling and automatic downloading.</summary>
    public async Task SubmitAsync(CancellationToken cancellationToken = default)
    {
        if (!CanSubmit)
        {
            if (!IsConfigured)
            {
                StatusMessage = Sync.ConfigureServerFirst;
            }

            return;
        }

        if (!ShareLinkParser.TryExtractSpotifyUrl(Url, out var url))
        {
            StatusMessage = Sync.EnterSpotifyLink;
            return;
        }

        if (TryGetPlaylistUrl(url, out var playlistUrl))
        {
            // Playlist becomes a live playlist: tracks stored once in Music/MusicSync/All, order in a playlist
            // .m3u8 file named after the playlist (legacy folder name). PC snapshot takes minutes, so run in background.
            var directIgnored = UseSpotifyDirect;
            Url = string.Empty;
            StatusMessage = string.IsNullOrWhiteSpace(FolderName)
                ? Sync.AddingPlaylist
                : Sync.AddingPlaylistIgnoringFolder;
            if (directIgnored)
            {
                StatusMessage = $"{StatusMessage} {Sync.PlaylistsUseSpotDl}";
            }

            StartPlaylistWork(token => _playlistUpdates!.AddPlaylistAsync(playlistUrl, token));
            return;
        }

        var engine = UseSpotifyDirect && IsSpotifyDirectAvailable ? DownloadEngine.SpotifyDirect : DownloadEngine.SpotDl;
        IsBusy = true;
        try
        {
            await _orchestrator.StartJobAsync(url, engine, FolderName, cancellationToken);
            _ = _orchestrator.EnsurePolling();
            Url = string.Empty;
            StatusMessage = Sync.JobSubmitted;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusMessage = Text.Format(Sync.JobSubmitFailed, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }

        RefreshJobs();
    }

    /// <summary>"Cancel" button of a job row; the row shows the result.</summary>
    public Task CancelJobAsync(Guid jobId) => _orchestrator.CancelJobAsync(jobId);

    /// <summary>
    /// "Update playlists" button: downloads new tracks for every indexed playlist and refreshes .m3u8 files.
    /// Runs in background (with ForegroundService notification); the returned task completes when work finishes.
    /// </summary>
    public Task UpdatePlaylistsAsync()
    {
        if (_playlistUpdates is null)
        {
            return Task.CompletedTask;
        }

        if (!IsConfigured)
        {
            SetPlaylistStatus(Sync.ConfigureServerFirst);
            return Task.CompletedTask;
        }

        if (IsUpdatingPlaylists)
        {
            return PlaylistWork;
        }

        StartPlaylistWork(token => _playlistUpdates.UpdateAllAsync(token));
        return PlaylistWork;
    }

    private void StartPlaylistWork(Func<CancellationToken, Task> work)
    {
        PlaylistWork = RunPlaylistWorkAsync(work);
        RefreshPlaylists();
    }

    private async Task RunPlaylistWorkAsync(Func<CancellationToken, Task> work)
    {
        try
        {
            await work(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _platform.RunOnUiThread(() => SetPlaylistStatus(Text.Format(Sync.PlaylistUpdateFailed, ex.Message)));
        }
    }

    private void RefreshPlaylists()
    {
        if (_playlistUpdates is null)
        {
            return;
        }

        var entries = _playlistUpdates.Playlists;
        var results = _playlistUpdates.LastResults;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var result = results.FirstOrDefault(r => string.Equals(r.Url, entry.Url, StringComparison.Ordinal));
            var existing = Playlists.FirstOrDefault(item => string.Equals(item.Url, entry.Url, StringComparison.Ordinal));
            if (existing is null)
            {
                Playlists.Insert(i, new MainPlaylistItem(entry, result));
            }
            else
            {
                existing.Update(entry, result);
                var index = Playlists.IndexOf(existing);
                if (index != i)
                {
                    Playlists.Move(index, i);
                }
            }
        }

        while (Playlists.Count > entries.Count)
        {
            Playlists.RemoveAt(Playlists.Count - 1);
        }

        var unassigned = _playlistUpdates.UnassignedTrackCount;
        var unassignedText = unassigned > 0
            ? Text.Format(Sync.UnassignedTracks, unassigned)
            : string.Empty;
        if (unassignedText != UnassignedTracksText)
        {
            UnassignedTracksText = unassignedText;
            OnPropertyChanged(nameof(UnassignedTracksText));
        }

        SetPlaylistStatus(_playlistUpdates.StatusMessage);
        var running = _playlistUpdates.IsRunning;
        if (running != IsUpdatingPlaylists)
        {
            IsUpdatingPlaylists = running;
            OnPropertyChanged(nameof(IsUpdatingPlaylists));
            OnPropertyChanged(nameof(CanUpdatePlaylists));
        }

        UpdateKeepScreenOn();
    }

    private void SetPlaylistStatus(string message)
    {
        if (message != PlaylistStatus)
        {
            PlaylistStatus = message;
            OnPropertyChanged(nameof(PlaylistStatus));
        }
    }

    private void OnLinkReceived(object? sender, string url) =>
        _platform.RunOnUiThread(() =>
        {
            // Link from Android Share while the app is open: fill the input and clear the inbox.
            _inbox.ConsumePendingUrl();
            Url = url;
        });

    private void RefreshJobs()
    {
        var snapshots = _orchestrator.Jobs;
        for (var i = 0; i < snapshots.Count; i++)
        {
            var snapshot = snapshots[i];
            var existing = Jobs.FirstOrDefault(item => item.JobId == snapshot.JobId);
            if (existing is null)
            {
                Jobs.Insert(i, new MainJobItem(snapshot));
            }
            else
            {
                existing.Update(snapshot);
                var index = Jobs.IndexOf(existing);
                if (index != i)
                {
                    Jobs.Move(index, i);
                }
            }
        }

        UpdateKeepScreenOn();
    }

    private void UpdateKeepScreenOn()
    {
        var keepOn = _orchestrator.HasActiveJobs || _playlistUpdates is { IsRunning: true };
        if (keepOn != _keepScreenOn)
        {
            _keepScreenOn = keepOn;
            _platform.SetKeepScreenOn(keepOn);
        }
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>Job row in the main screen list.</summary>
public sealed class MainJobItem : INotifyPropertyChanged
{
    private SyncJobSnapshot _snapshot;

    public MainJobItem(SyncJobSnapshot snapshot)
    {
        _snapshot = snapshot;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Guid JobId => _snapshot.JobId;

    public string Title => _snapshot.FolderName ?? _snapshot.Url;

    public string Subtitle => $"{(_snapshot.Engine == DownloadEngine.SpotifyDirect ? "Spotify Direct" : "spotDL")} · {PhaseText}";

    public string PhaseText => _snapshot.Phase switch
    {
        SyncJobPhase.Processing when _snapshot.TotalFiles > 0 =>
            Text.Format(Sync.PhaseProcessingProgress, _snapshot.ReadyFiles, _snapshot.TotalFiles),
        SyncJobPhase.Processing => Sync.PhaseProcessing,
        SyncJobPhase.Transferring =>
            Text.Format(
                Sync.PhaseTransferring,
                _snapshot.SavedFiles + _snapshot.SkippedFiles + _snapshot.FailedFiles,
                _snapshot.TotalFiles),
        SyncJobPhase.Completed => Sync.PhaseCompleted,
        SyncJobPhase.Cancelled => Sync.PhaseCancelled,
        _ => Sync.PhaseFailed
    };

    public double Progress => _snapshot.Progress;

    public string LastMessage => _snapshot.LastMessage;

    public bool IsActive => _snapshot.IsActive;

    public void Update(SyncJobSnapshot snapshot)
    {
        if (snapshot == _snapshot)
        {
            return;
        }

        _snapshot = snapshot;
        foreach (var name in new[] { nameof(Title), nameof(Subtitle), nameof(PhaseText), nameof(Progress), nameof(LastMessage), nameof(IsActive) })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
