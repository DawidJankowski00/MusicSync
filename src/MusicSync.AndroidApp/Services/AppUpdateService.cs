using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;
namespace MusicSync.AndroidApp.Services;

/// <summary>Setting and state of the app update check (on Android: Preferences).</summary>
public sealed record AppUpdateState(
    bool CheckOnStartup = true,
    DateTimeOffset? LastCheckUtc = null,
    string? LastNotifiedVersion = null);

public interface IAppUpdateStateStore
{
    AppUpdateState Load();

    void Save(AppUpdateState state);
}

public enum AppInstallStart
{
    /// <summary>The system install window opened; the user confirms (or cancels).</summary>
    InstallerOpened,

    /// <summary>No "Install unknown apps" permission: that setting was opened, nothing was installed.</summary>
    PermissionRequired
}

/// <summary>Hands the verified APK to the system installer (on Android: PackageInstaller session).</summary>
public interface IAppUpdateInstaller
{
    event Action<AppInstallSessionOutcome>? InstallCompleted;

    AppInstallStart Install(string apkPath);
}

/// <summary>New version notification after the startup check.</summary>
public interface IAppUpdateNotifier
{
    void NotifyUpdateAvailable(AppVersion version);
}

public enum AppUpdateCheckOutcome
{
    UpToDate,
    Available,
    NoRelease,
    Unavailable,
    RateLimited,
    InvalidRelease
}

public sealed record AppUpdateCheckResult(AppUpdateCheckOutcome Outcome, string Message, AppUpdateRelease? Release = null);

public enum AppUpdateInstallOutcome
{
    InstallerOpened,
    PermissionRequired,
    SignatureMismatch,
    VerificationFailed,
    DownloadFailed,
    InstallFailed
}

/// <param name="ApkPath">The verified file (when the download worked), to reopen the installer without downloading again.</param>
public sealed record AppUpdateInstallResult(AppUpdateInstallOutcome Outcome, string Message, string? ApkPath = null);

/// <summary>
/// App update from GitHub Releases: version comparison, APK download and verification, hand-off to the
/// system installer and a startup check at most once a day. No Android here: the platform is behind
/// <see cref="IAppUpdateInstaller"/>, <see cref="IAppUpdateNotifier"/> and <see cref="IAppUpdateStateStore"/>.
/// </summary>
public sealed class AppUpdateService
{
    /// <summary>The startup check runs at most once per this interval.</summary>
    public static readonly TimeSpan StartupCheckInterval = TimeSpan.FromDays(1);

    private readonly IAppUpdateReleaseSource _releases;
    private readonly AppUpdateDownloader _downloader;
    private readonly IAppUpdateInstaller _installer;
    private readonly IAppUpdateStateStore _store;
    private readonly IAppUpdateNotifier _notifier;
    private readonly IAppSignatureReader? _signatureReader;
    private readonly string _installedVersion;

    public AppUpdateService(
        IAppUpdateReleaseSource releases,
        AppUpdateDownloader downloader,
        IAppUpdateInstaller installer,
        IAppUpdateStateStore store,
        IAppUpdateNotifier notifier,
        string installedVersion,
        IAppSignatureReader? signatureReader = null)
    {
        _releases = releases ?? throw new ArgumentNullException(nameof(releases));
        _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
        _installer = installer ?? throw new ArgumentNullException(nameof(installer));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _installedVersion = installedVersion ?? string.Empty;
        _signatureReader = signatureReader;
        _installer.InstallCompleted += OnInstallerCompleted;
    }

    /// <summary>Fires when the system installer session reports a failure, conflict, or cancellation.</summary>
    public event Action<string>? InstallOutcomeReported;

    /// <summary>Installed version as MAJOR.MINOR.PATCH (or the package text when it is unusual).</summary>
    public string InstalledVersionText =>
        AppVersion.TryParse(_installedVersion, out var installed, out _) ? installed.ToString() : _installedVersion;

    public IAppUpdateStateStore Store => _store;

    public async Task<AppUpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        var lookup = await _releases.GetLatestAsync(cancellationToken).ConfigureAwait(false);
        return Decide(_installedVersion, lookup);
    }

    /// <summary>What to show after asking for the latest release.</summary>
    public static AppUpdateCheckResult Decide(string installedVersion, AppUpdateLookup lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        switch (lookup.Status)
        {
            case AppUpdateLookupStatus.NetworkError:
                return new AppUpdateCheckResult(AppUpdateCheckOutcome.Unavailable, SettingsUpdate.NoConnection);
            case AppUpdateLookupStatus.RateLimited:
                return new AppUpdateCheckResult(AppUpdateCheckOutcome.RateLimited, SettingsUpdate.RateLimited);
            case AppUpdateLookupStatus.NoRelease:
                return new AppUpdateCheckResult(AppUpdateCheckOutcome.NoRelease, SettingsUpdate.NoRelease);
            case AppUpdateLookupStatus.InvalidRelease:
                return new AppUpdateCheckResult(AppUpdateCheckOutcome.InvalidRelease, Text.Format(SettingsUpdate.InvalidRelease, lookup.Detail));
        }

        var release = lookup.Release!;
        // A version with an unusual number (such as a manual build) counts as the oldest: the release is newer anyway.
        var installed = AppVersion.TryParse(installedVersion, out var parsed, out _) ? parsed : new AppVersion(0, 0, 0);
        return release.Version > installed
            ? new AppUpdateCheckResult(AppUpdateCheckOutcome.Available, Text.Format(SettingsUpdate.Available, release.Version), release)
            : new AppUpdateCheckResult(AppUpdateCheckOutcome.UpToDate, Text.Format(SettingsUpdate.UpToDate, installed));
    }

    /// <summary>
    /// Downloads and verifies the APK, then opens the system installer. Without the "Install unknown apps"
    /// permission it opens that setting; the verified file stays, so after coming back one more press is enough.
    /// </summary>
    public async Task<AppUpdateInstallResult> DownloadAndInstallAsync(
        AppUpdateRelease release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        var download = await _downloader.DownloadAsync(release, progress, cancellationToken).ConfigureAwait(false);
        switch (download.Status)
        {
            case AppUpdateDownloadStatus.NetworkError:
                return new AppUpdateInstallResult(AppUpdateInstallOutcome.DownloadFailed, SettingsUpdate.DownloadInterrupted);
            case AppUpdateDownloadStatus.MissingChecksum:
            case AppUpdateDownloadStatus.SizeMismatch:
            case AppUpdateDownloadStatus.ChecksumMismatch:
                return new AppUpdateInstallResult(
                    AppUpdateInstallOutcome.VerificationFailed,
                    SettingsUpdate.ChecksumFailed);
        }

        return InstallVerified(download.ApkPath!, release.Version);
    }

    /// <summary>Opens the installer for a file that already passed verification (for example after the install permission was granted).</summary>
    public AppUpdateInstallResult InstallVerified(string apkPath, AppVersion version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apkPath);
        if (!File.Exists(apkPath))
        {
            return new AppUpdateInstallResult(AppUpdateInstallOutcome.InstallFailed, SettingsUpdate.FileMissing);
        }

        if (_signatureReader is not null &&
            AppSignatureVerifier.Verify(_signatureReader, apkPath) == ApkSignatureMatch.Mismatch)
        {
            return new AppUpdateInstallResult(
                AppUpdateInstallOutcome.SignatureMismatch,
                SettingsUpdate.SignatureMismatch) { ApkPath = apkPath };
        }

        try
        {
            return _installer.Install(apkPath) switch
            {
                AppInstallStart.PermissionRequired => new AppUpdateInstallResult(
                    AppUpdateInstallOutcome.PermissionRequired,
                    SettingsUpdate.AllowUnknownSources) { ApkPath = apkPath },
                _ => new AppUpdateInstallResult(
                    AppUpdateInstallOutcome.InstallerOpened,
                    Text.Format(SettingsUpdate.ConfirmInstall, version)) { ApkPath = apkPath }
            };
        }
        catch (Exception ex)
        {
            return new AppUpdateInstallResult(AppUpdateInstallOutcome.InstallFailed, Text.Format(SettingsUpdate.InstallerOpenFailed, ex.Message));
        }
    }

    /// <summary>Maps an async system installer outcome to a localized user message, or null on success.</summary>
    public static string? DescribeInstallOutcome(AppInstallSessionOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return outcome.Status switch
        {
            AppInstallSessionStatus.Success => null,
            AppInstallSessionStatus.Aborted => SettingsUpdate.InstallCancelled,
            AppInstallSessionStatus.Conflict => SettingsUpdate.SignatureMismatch,
            AppInstallSessionStatus.Storage => SettingsUpdate.InstallFailedStorage,
            AppInstallSessionStatus.Incompatible => SettingsUpdate.InstallFailedIncompatible,
            AppInstallSessionStatus.Invalid => SettingsUpdate.InstallFailedInvalid,
            AppInstallSessionStatus.Blocked => SettingsUpdate.InstallFailedBlocked,
            _ => string.IsNullOrWhiteSpace(outcome.Detail)
                ? SettingsUpdate.InstallFailedGeneric
                : Text.Format(SettingsUpdate.InstallFailedDetail, outcome.Detail.Trim())
        };
    }

    private void OnInstallerCompleted(AppInstallSessionOutcome outcome)
    {
        if (DescribeInstallOutcome(outcome) is { } message)
        {
            InstallOutcomeReported?.Invoke(message);
        }
    }

    /// <summary>Whether the app should check for an update at startup (enabled and a day has passed).</summary>
    public static bool ShouldCheckOnStartup(AppUpdateState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.CheckOnStartup &&
               (state.LastCheckUtc is not { } last || now - last >= StartupCheckInterval || last > now);
    }

    /// <summary>
    /// Startup check: at most once a day, one notification per version. A network error does not count as a
    /// check (it tries again at the next start); no error escapes.
    /// </summary>
    public async Task<AppUpdateCheckResult?> CheckOnStartupAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        AppUpdateState state;
        try
        {
            state = _store.Load();
        }
        catch (Exception)
        {
            return null;
        }

        if (!ShouldCheckOnStartup(state, now))
        {
            return null;
        }

        AppUpdateCheckResult result;
        try
        {
            result = await CheckAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }

        if (result.Outcome == AppUpdateCheckOutcome.Unavailable)
        {
            return result;
        }

        state = state with { LastCheckUtc = now };
        var version = result.Release?.Version.ToString();
        if (result.Outcome == AppUpdateCheckOutcome.Available &&
            !string.Equals(state.LastNotifiedVersion, version, StringComparison.Ordinal))
        {
            try
            {
                _notifier.NotifyUpdateAvailable(result.Release!.Version);
                state = state with { LastNotifiedVersion = version };
            }
            catch (Exception)
            {
                // The notification is a bonus; the version is shown in Settings anyway.
            }
        }

        try
        {
            _store.Save(state);
        }
        catch (Exception)
        {
        }

        return result;
    }
}
