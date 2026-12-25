using MusicSync.PcServer.Configuration;
using MusicSync.PcTray.Hosting;

namespace MusicSync.PcTray.Updates;

public enum UpdateActivity
{
    Idle,
    Checking,
    Downloading,
    StartingInstaller
}

/// <summary>What the tray and the configuration window show about updates.</summary>
public sealed record UpdateState(
    ReleaseVersion Current,
    UpdateActivity Activity = UpdateActivity.Idle,
    UpdateCheckResult? LastCheck = null,
    UpdateDownloadStatus? DownloadFailure = null,
    InstallLaunchStatus? InstallFailure = null,
    string? Detail = null)
{
    public ServerRelease? AvailableRelease => LastCheck is { IsUpdateAvailable: true } check ? check.Release : null;
}

/// <summary>
/// One place for update work shared by the tray and the configuration window: the result of the last check (daily or
/// manual), "check now", and "install": download and verify the installer, then start it silently. When the installer
/// has started, <see cref="InstallerStarted"/> asks the app to close so the installer can replace its files.
/// Events may come from any thread.
/// </summary>
public sealed class UpdateCoordinator
{
    private readonly ServerUpdateChecker _checker;
    private readonly IServerUpdateDownloader _downloader;
    private readonly UpdateInstaller _installer;
    private readonly ServerSettingsStore? _settingsStore;
    private readonly InterruptionGuard? _interruptions;
    private readonly object _gate = new();
    private UpdateState _state;
    private ReleaseVersion? _announced;

    public UpdateCoordinator(
        ServerUpdateChecker checker,
        IServerUpdateDownloader downloader,
        UpdateInstaller installer,
        ServerSettingsStore? settingsStore = null,
        InterruptionGuard? interruptions = null)
    {
        _checker = checker ?? throw new ArgumentNullException(nameof(checker));
        _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
        _installer = installer ?? throw new ArgumentNullException(nameof(installer));
        _settingsStore = settingsStore;
        _interruptions = interruptions;
        _state = new UpdateState(checker.Current);
    }

    public event Action<UpdateState>? StateChanged;

    /// <summary>A newer release was found for the first time in this session (for one tray notification per version).</summary>
    public event Action<ServerRelease>? UpdateFound;

    /// <summary>The installer runs; the app must exit now.</summary>
    public event Action? InstallerStarted;

    public UpdateState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public ReleaseVersion Current => _checker.Current;

    /// <summary>The "check automatically" setting (Server:Updates:AutoCheck); on when the file cannot be read.</summary>
    public bool AutoCheckEnabled
    {
        get
        {
            if (_settingsStore is null)
            {
                return true;
            }

            try
            {
                return _settingsStore.LoadUpdateSettings().AutoCheck;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return true;
            }
        }
    }

    /// <summary>Saves the "check automatically" setting at once; returns the error text, or null when saved.</summary>
    public string? SetAutoCheck(bool enabled)
    {
        if (_settingsStore is null)
        {
            return null;
        }

        try
        {
            _settingsStore.SaveUpdateSettings(new ServerUpdateSettings(enabled));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return ex.Message;
        }
    }

    /// <summary>Result of an automatic (scheduled) check.</summary>
    public void ReportCheck(UpdateCheckResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        bool changed;
        lock (_gate)
        {
            // A daily check never interrupts a download or install in progress.
            changed = _state.Activity == UpdateActivity.Idle;
            if (changed)
            {
                _state = new UpdateState(Current, LastCheck: result);
            }
        }

        if (changed)
        {
            Publish(result);
        }
    }

    public async Task<UpdateCheckResult?> CheckNowAsync(CancellationToken cancellationToken = default)
    {
        if (!TryBegin(UpdateActivity.Checking, keepLastCheck: true))
        {
            return null;
        }

        UpdateCheckResult result;
        try
        {
            result = await _checker.CheckAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            SetState(State with { Activity = UpdateActivity.Idle });
            throw;
        }

        lock (_gate)
        {
            _state = new UpdateState(Current, LastCheck: result);
        }

        Publish(result);
        return result;
    }

    /// <summary>
    /// Downloads, verifies and starts the installer of the available release. True when the installer runs. With music
    /// downloads in progress the user is asked first; after a "no" the offer stays.
    /// </summary>
    public async Task<bool> InstallAsync(CancellationToken cancellationToken = default)
    {
        var release = State.AvailableRelease;
        if (release is null || State.Activity != UpdateActivity.Idle)
        {
            return false;
        }

        var agreed = _interruptions is { HasActiveJobs: true };
        if ((agreed && !_interruptions!.MayInterrupt(InterruptionReason.Update)) ||
            !TryBegin(UpdateActivity.Downloading, keepLastCheck: true))
        {
            return false;
        }

        UpdateDownloadResult download;
        try
        {
            download = await _downloader.DownloadAsync(release, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            SetState(State with { Activity = UpdateActivity.Idle });
            throw;
        }

        if (download.Status != UpdateDownloadStatus.Verified || download.InstallerPath is null)
        {
            SetState(State with { Activity = UpdateActivity.Idle, DownloadFailure = download.Status, Detail = download.Detail });
            return false;
        }

        // A music download may have started while the installer was downloading.
        if (!agreed && _interruptions?.MayInterrupt(InterruptionReason.Update) == false)
        {
            SetState(State with { Activity = UpdateActivity.Idle });
            return false;
        }

        SetState(State with { Activity = UpdateActivity.StartingInstaller });
        var launch = _installer.Launch(download.InstallerPath);
        if (launch.Status != InstallLaunchStatus.Started)
        {
            SetState(State with { Activity = UpdateActivity.Idle, InstallFailure = launch.Status, Detail = launch.Detail });
            return false;
        }

        InstallerStarted?.Invoke();
        return true;
    }

    private bool TryBegin(UpdateActivity activity, bool keepLastCheck)
    {
        UpdateState next;
        lock (_gate)
        {
            if (_state.Activity != UpdateActivity.Idle)
            {
                return false;
            }

            next = new UpdateState(Current, activity, keepLastCheck ? _state.LastCheck : null);
            _state = next;
        }

        StateChanged?.Invoke(next);
        return true;
    }

    private void SetState(UpdateState next)
    {
        lock (_gate)
        {
            _state = next;
        }

        StateChanged?.Invoke(next);
    }

    private void Publish(UpdateCheckResult result)
    {
        StateChanged?.Invoke(State);

        if (result is { IsUpdateAvailable: true, Release: { } release })
        {
            bool first;
            lock (_gate)
            {
                first = _announced != release.Version;
                _announced = release.Version;
            }

            if (first)
            {
                UpdateFound?.Invoke(release);
            }
        }
    }
}
