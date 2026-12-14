using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// The "App update" section of the Settings screen: installed version, "Check for updates", the state
/// (up to date / X.Y.Z available / downloading / error), the download-and-install button and the startup
/// check switch. No MAUI: unit tested with a fake release source and installer.
/// </summary>
public sealed class AppUpdateSettingsViewModel : INotifyPropertyChanged
{
    private readonly AppUpdateService _service;
    private readonly Action<Action> _dispatch;
    private AppUpdateRelease? _available;
    private string? _verifiedApkPath;
    private string _statusMessage = string.Empty;
    private bool _isBusy;
    private bool _checkOnStartup = true;

    /// <param name="dispatch">Moves state changes to the UI thread (download progress comes from a background thread).</param>
    public AppUpdateSettingsViewModel(AppUpdateService service, Action<Action>? dispatch = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _dispatch = dispatch ?? (action => action());
        _service.InstallOutcomeReported += message => _dispatch(() => StatusMessage = message);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string InstalledVersionText => Text.Format(SettingsUpdate.InstalledVersion, _service.InstalledVersionText);

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsNotBusy));
            }
        }
    }

    public bool IsNotBusy => !IsBusy;

    /// <summary>Newer version found by the last check.</summary>
    public AppUpdateRelease? AvailableRelease
    {
        get => _available;
        private set
        {
            if (!Equals(_available, value))
            {
                _available = value;
                _verifiedApkPath = null;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsUpdateAvailable));
                OnPropertyChanged(nameof(InstallButtonText));
            }
        }
    }

    public bool IsUpdateAvailable => AvailableRelease is not null;

    public string InstallButtonText => AvailableRelease is { } release
        ? Text.Format(SettingsUpdate.InstallVersion, release.Version)
        : SettingsUpdate.Install;

    public bool CheckOnStartup
    {
        get => _checkOnStartup;
        set
        {
            if (value == _checkOnStartup)
            {
                return;
            }

            try
            {
                _service.Store.Save(_service.Store.Load() with { CheckOnStartup = value });
                _checkOnStartup = value;
            }
            catch (Exception ex)
            {
                StatusMessage = Text.Format(SettingsUpdate.SettingChangeFailed, ex.Message);
            }

            OnPropertyChanged();
        }
    }

    public void Load()
    {
        try
        {
            _checkOnStartup = _service.Store.Load().CheckOnStartup;
        }
        catch (Exception ex)
        {
            StatusMessage = Text.Format(SettingsUpdate.SettingsLoadFailed, ex.Message);
        }

        OnPropertyChanged(nameof(CheckOnStartup));
        OnPropertyChanged(nameof(InstalledVersionText));
    }

    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusMessage = SettingsUpdate.Checking;
        try
        {
            var result = await _service.CheckAsync(cancellationToken).ConfigureAwait(false);
            _dispatch(() =>
            {
                AvailableRelease = result.Outcome == AppUpdateCheckOutcome.Available ? result.Release : null;
                StatusMessage = result.Message;
            });
        }
        catch (OperationCanceledException)
        {
            _dispatch(() => StatusMessage = SettingsUpdate.CheckCancelled);
        }
        catch (Exception ex)
        {
            _dispatch(() => StatusMessage = Text.Format(SettingsUpdate.CheckFailed, ex.Message));
        }
        finally
        {
            _dispatch(() => IsBusy = false);
        }
    }

    public async Task InstallAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy || AvailableRelease is not { } release)
        {
            return;
        }

        IsBusy = true;
        try
        {
            AppUpdateInstallResult result;
            if (_verifiedApkPath is { } path && File.Exists(path))
            {
                // The file is already verified (for example the user came back after granting the install permission).
                result = await Task.Run(() => _service.InstallVerified(path, release.Version), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                StatusMessage = Text.Format(SettingsUpdate.Downloading, release.Version);
                var progress = new InlineProgress(fraction => _dispatch(() =>
                    StatusMessage = Text.Format(
                        SettingsUpdate.DownloadingProgress,
                        release.Version,
                        Math.Clamp((int)(fraction * 100), 0, 100))));
                result = await _service.DownloadAndInstallAsync(release, progress, cancellationToken).ConfigureAwait(false);
            }

            _dispatch(() =>
            {
                _verifiedApkPath = result.ApkPath;
                StatusMessage = result.Message;
            });
        }
        catch (OperationCanceledException)
        {
            _dispatch(() => StatusMessage = SettingsUpdate.DownloadCancelled);
        }
        catch (Exception ex)
        {
            _dispatch(() => StatusMessage = Text.Format(SettingsUpdate.DownloadFailedWith, ex.Message));
        }
        finally
        {
            _dispatch(() => IsBusy = false);
        }
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Progress reported immediately (no synchronization context); it reaches the UI through dispatch.</summary>
    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        private int _lastPercent = -1;

        public void Report(double value)
        {
            var percent = (int)(value * 100);
            if (percent != _lastPercent)
            {
                _lastPercent = percent;
                report(value);
            }
        }
    }
}
