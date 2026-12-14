using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using MusicSync.AndroidApp.Services;
using AndroidUri = Android.Net.Uri;
using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;

namespace MusicSync.AndroidApp.AppUpdate;

/// <summary>
/// FileProvider only for the folder with downloaded updates (cache/app-updates). The system installer gets
/// a one-time read permission for that one file (FLAG_GRANT_READ_URI_PERMISSION).
/// </summary>
[ContentProvider([Authority], Exported = false, GrantUriPermissions = true)]
[MetaData("android.support.FILE_PROVIDER_PATHS", Resource = "@xml/app_update_paths")]
public sealed class AppUpdateFileProvider : AndroidX.Core.Content.FileProvider
{
    /// <summary>A constant because the attribute needs one; equals the ApplicationId from the csproj + ".appupdate".</summary>
    public const string Authority = "com.musicsync.app.appupdate";
}

/// <summary>
/// Reads SHA-256 signing certificate digests for the running app and a downloaded APK via
/// PackageManager GET_SIGNING_CERTIFICATES.
/// </summary>
public sealed class AndroidAppSignatureReader(Context context) : IAppSignatureReader
{
    public IReadOnlyList<string> GetInstalledSignerDigests()
    {
        try
        {
            var packageManager = context.PackageManager;
            var packageName = context.PackageName;
            if (packageManager is null || string.IsNullOrEmpty(packageName))
            {
                return [];
            }

            var info = GetPackageInfoWithSigners(packageManager, packageName);
            return ExtractDigests(info);
        }
        catch (Exception)
        {
            return [];
        }
    }

    public IReadOnlyList<string> GetApkSignerDigests(string apkPath)
    {
        if (string.IsNullOrWhiteSpace(apkPath) || !File.Exists(apkPath))
        {
            return [];
        }

        try
        {
            var packageManager = context.PackageManager;
            if (packageManager is null)
            {
                return [];
            }

            var info = GetArchiveInfoWithSigners(packageManager, apkPath);
            return ExtractDigests(info);
        }
        catch (Exception)
        {
            return [];
        }
    }

    private static PackageInfo? GetPackageInfoWithSigners(PackageManager packageManager, string packageName)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            return packageManager.GetPackageInfo(
                packageName,
                PackageManager.PackageInfoFlags.Of((long)PackageInfoFlags.SigningCertificates));
        }

#pragma warning disable CA1422
        return packageManager.GetPackageInfo(packageName, PackageInfoFlags.SigningCertificates);
#pragma warning restore CA1422
    }

    private static PackageInfo? GetArchiveInfoWithSigners(PackageManager packageManager, string apkPath)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            return packageManager.GetPackageArchiveInfo(
                apkPath,
                PackageManager.PackageInfoFlags.Of((long)PackageInfoFlags.SigningCertificates));
        }

#pragma warning disable CA1422
        return packageManager.GetPackageArchiveInfo(apkPath, PackageInfoFlags.SigningCertificates);
#pragma warning restore CA1422
    }

    private static IReadOnlyList<string> ExtractDigests(PackageInfo? info)
    {
        var signingInfo = info?.SigningInfo;
        if (signingInfo is null)
        {
            return [];
        }

        var signatures = signingInfo.HasMultipleSigners
            ? signingInfo.GetApkContentsSigners()
            : signingInfo.GetSigningCertificateHistory() ?? signingInfo.GetApkContentsSigners();
        if (signatures is null || signatures.Length == 0)
        {
            return [];
        }

        var digests = new List<string>(signatures.Length);
        foreach (var signature in signatures)
        {
            var bytes = signature?.ToByteArray();
            if (bytes is { Length: > 0 })
            {
                digests.Add(Convert.ToHexStringLower(SHA256.HashData(bytes)));
            }
        }

        return digests;
    }
}

internal static class AppUpdateInstallResults
{
    public static event Action<AppInstallSessionOutcome>? OutcomeReceived;

    public static void Publish(AppInstallSessionOutcome outcome) => OutcomeReceived?.Invoke(outcome);
}

/// <summary>Receives PackageInstaller session status callbacks and launches the user confirmation prompt.</summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class AppUpdateInstallReceiver : BroadcastReceiver
{
    public const string ActionInstallResult = "com.musicsync.app.action.APP_UPDATE_INSTALL_RESULT";

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent is null)
        {
            return;
        }

        var statusCode = intent.GetIntExtra(PackageInstaller.ExtraStatus, (int)PackageInstallStatus.Failure);
        var status = (PackageInstallStatus)statusCode;
        if (status == PackageInstallStatus.PendingUserAction)
        {
            var confirmIntent = ReadConfirmIntent(intent);
            if (confirmIntent is not null)
            {
                confirmIntent.AddFlags(ActivityFlags.NewTask);
                context.StartActivity(confirmIntent);
            }

            return;
        }

        var detail = intent.GetStringExtra(PackageInstaller.ExtraStatusMessage);
        var normalized = status switch
        {
            PackageInstallStatus.Success => AppInstallSessionStatus.Success,
            PackageInstallStatus.FailureAborted => AppInstallSessionStatus.Aborted,
            PackageInstallStatus.FailureConflict => AppInstallSessionStatus.Conflict,
            PackageInstallStatus.FailureIncompatible => AppInstallSessionStatus.Incompatible,
            PackageInstallStatus.FailureStorage => AppInstallSessionStatus.Storage,
            PackageInstallStatus.FailureInvalid => AppInstallSessionStatus.Invalid,
            PackageInstallStatus.FailureBlocked => AppInstallSessionStatus.Blocked,
            _ => AppInstallSessionStatus.Failed
        };

        AppUpdateInstallResults.Publish(new AppInstallSessionOutcome(normalized, detail));
    }

    private static Intent? ReadConfirmIntent(Intent intent)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            return intent.GetParcelableExtra(Intent.ExtraIntent, Java.Lang.Class.FromType(typeof(Intent))) as Intent;
        }

#pragma warning disable CA1422
        return intent.GetParcelableExtra(Intent.ExtraIntent) as Intent;
#pragma warning restore CA1422
    }
}

/// <summary>
/// Opens a PackageInstaller session for a verified APK and reports terminal failure/conflict results.
/// Without the "Install unknown apps" permission it opens that permission screen for MusicSync;
/// it never installs anything without the user's confirmation.
/// </summary>
public sealed class AndroidAppUpdateInstaller : IAppUpdateInstaller
{
    private readonly Context _context;

    public AndroidAppUpdateInstaller(Context context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        AppUpdateInstallResults.OutcomeReceived += outcome => InstallCompleted?.Invoke(outcome);
    }

    public event Action<AppInstallSessionOutcome>? InstallCompleted;

    public AppInstallStart Install(string apkPath)
    {
        var packageManager = _context.PackageManager ?? throw new InvalidOperationException("PackageManager is not available.");
        if (!packageManager.CanRequestPackageInstalls())
        {
            var settings = new Intent(
                    Android.Provider.Settings.ActionManageUnknownAppSources,
                    AndroidUri.Parse("package:" + _context.PackageName))
                .AddFlags(ActivityFlags.NewTask);
            _context.StartActivity(settings);
            return AppInstallStart.PermissionRequired;
        }

        var fileInfo = new FileInfo(apkPath);
        if (!fileInfo.Exists || fileInfo.Length <= 0)
        {
            throw new FileNotFoundException("Verified update APK is missing.", apkPath);
        }

        var packageInstaller = packageManager.PackageInstaller;
        var sessionParams = new PackageInstaller.SessionParams(PackageInstallMode.FullInstall);
        if (!string.IsNullOrEmpty(_context.PackageName))
        {
            sessionParams.SetAppPackageName(_context.PackageName);
        }

        sessionParams.SetSize(fileInfo.Length);
        var sessionId = packageInstaller.CreateSession(sessionParams);
        PackageInstaller.Session? session = null;
        try
        {
            session = packageInstaller.OpenSession(sessionId);
            using (var input = File.OpenRead(apkPath))
            using (var output = session.OpenWrite("musicsync-update.apk", 0, fileInfo.Length))
            {
                input.CopyTo(output);
                session.Fsync(output);
            }

            var callbackIntent = new Intent(_context, typeof(AppUpdateInstallReceiver))
                .SetAction(AppUpdateInstallReceiver.ActionInstallResult);
            var flags = PendingIntentFlags.UpdateCurrent;
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                flags |= PendingIntentFlags.Mutable;
            }

            var statusReceiver = PendingIntent.GetBroadcast(_context, sessionId, callbackIntent, flags);
            session.Commit(statusReceiver!.IntentSender);
            return AppInstallStart.InstallerOpened;
        }
        catch
        {
            try
            {
                session?.Abandon();
                packageInstaller.AbandonSession(sessionId);
            }
            catch (Exception)
            {
            }

            throw;
        }
        finally
        {
            session?.Dispose();
        }
    }
}

/// <summary>"New version available" notification (its own channel, so it can be muted).</summary>
public sealed class AndroidAppUpdateNotifier(Context context) : IAppUpdateNotifier
{
    public const string ChannelId = "musicsync_app_update";
    private const int NotificationId = 4103;

    public void NotifyUpdateAvailable(AppVersion version)
    {
        if (context.GetSystemService(Context.NotificationService) is not NotificationManager manager)
        {
            return;
        }

        if (manager.GetNotificationChannel(ChannelId) is null)
        {
            manager.CreateNotificationChannel(new NotificationChannel(ChannelId, SettingsUpdate.NotificationChannelName, NotificationImportance.Default)
            {
                Description = SettingsUpdate.NotificationChannelDescription,
            });
        }

        var text = SettingsUpdate.NotificationText;
        var builder = new Notification.Builder(context, ChannelId)
            .SetContentTitle(Text.Format(SettingsUpdate.NotificationTitle, version))
            .SetContentText(text)
            .SetStyle(new Notification.BigTextStyle().BigText(text))
            .SetSmallIcon(Resource.Drawable.ic_stat_musicsync)
            .SetAutoCancel(true);

        var launchIntent = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName ?? string.Empty);
        if (launchIntent is not null)
        {
            launchIntent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
            builder.SetContentIntent(PendingIntent.GetActivity(
                context,
                NotificationId,
                launchIntent,
                PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable));
        }

        manager.Notify(NotificationId, builder.Build());
    }
}

/// <summary>The setting and the date of the last check, in Preferences.</summary>
public sealed class PreferencesAppUpdateStateStore : IAppUpdateStateStore
{
    private const string CheckOnStartupKey = "musicsync.app_update.check_on_startup";
    private const string LastCheckKey = "musicsync.app_update.last_check_utc";
    private const string LastNotifiedKey = "musicsync.app_update.last_notified_version";

    public AppUpdateState Load()
    {
        var lastRaw = Preferences.Default.Get(LastCheckKey, string.Empty);
        DateTimeOffset? last = DateTimeOffset.TryParse(lastRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;
        var notified = Preferences.Default.Get(LastNotifiedKey, string.Empty);
        return new AppUpdateState(
            Preferences.Default.Get(CheckOnStartupKey, true),
            last,
            string.IsNullOrEmpty(notified) ? null : notified);
    }

    public void Save(AppUpdateState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Preferences.Default.Set(CheckOnStartupKey, state.CheckOnStartup);
        Preferences.Default.Set(LastCheckKey, state.LastCheckUtc?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty);
        Preferences.Default.Set(LastNotifiedKey, state.LastNotifiedVersion ?? string.Empty);
    }
}

/// <summary>Builds the update service from the Android parts and runs the check at app startup.</summary>
public static class AppUpdateComposition
{
    /// <summary>Folder in the app cache (the same as in res/xml/app_update_paths.xml).</summary>
    public const string CacheSubdirectory = "app-updates";

    private static int _startupCheckStarted;

    // One client per process; the timeout covers waiting for headers (the APK download streams the body).
    private static readonly Lazy<HttpClient> Http = new(() => new HttpClient { Timeout = TimeSpan.FromSeconds(30) });

    public static AppUpdateService CreateService(Context context)
    {
        var appContext = context.ApplicationContext ?? context;
        return new AppUpdateService(
            new GitHubReleasesClient(Http.Value, ApiBaseOverride()),
            new AppUpdateDownloader(Http.Value, Path.Combine(appContext.CacheDir!.AbsolutePath, CacheSubdirectory)),
            new AndroidAppUpdateInstaller(appContext),
            new PreferencesAppUpdateStateStore(),
            new AndroidAppUpdateNotifier(appContext),
            AppInfo.Current.VersionString,
            new AndroidAppSignatureReader(appContext));
    }

    /// <summary>Background check at the first activity start in the process (the service itself keeps it to once a day).</summary>
    public static void CheckOnStartup(Context context)
    {
        if (Interlocked.Exchange(ref _startupCheckStarted, 1) != 0)
        {
            return;
        }

        var service = CreateService(context);
        _ = Task.Run(async () =>
        {
            try
            {
                await service.CheckOnStartupAsync(DateTimeOffset.UtcNow).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Android.Util.Log.Warn("MusicSyncAppUpdate", $"Update check at startup failed: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// Address of a fake release server for a manual test: only when the build got
    /// <c>-p:AppUpdateApiBase=http://…</c> (GitHub Actions releases do not, so they ask api.github.com).
    /// </summary>
    private static string? ApiBaseOverride() =>
        typeof(AppUpdateComposition).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "AppUpdateApiBase")?.Value;
}
