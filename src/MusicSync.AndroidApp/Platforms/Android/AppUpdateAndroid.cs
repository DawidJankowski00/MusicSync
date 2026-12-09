using System.Globalization;
using System.Reflection;
using Android.App;
using Android.Content;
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
/// Opens the system install window for a verified APK. Without the "Install unknown apps" permission it
/// opens that permission screen for MusicSync; it never installs anything without the user's confirmation.
/// </summary>
public sealed class AndroidAppUpdateInstaller(Context context) : IAppUpdateInstaller
{
    private const string ApkMimeType = "application/vnd.android.package-archive";

    public AppInstallStart Install(string apkPath)
    {
        var packageManager = context.PackageManager ?? throw new InvalidOperationException("PackageManager is not available.");
        if (!packageManager.CanRequestPackageInstalls())
        {
            var settings = new Intent(
                    Android.Provider.Settings.ActionManageUnknownAppSources,
                    AndroidUri.Parse("package:" + context.PackageName))
                .AddFlags(ActivityFlags.NewTask);
            context.StartActivity(settings);
            return AppInstallStart.PermissionRequired;
        }

        var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(
            context,
            AppUpdateFileProvider.Authority,
            new Java.IO.File(apkPath));
        var install = new Intent(Intent.ActionView)
            .SetDataAndType(uri, ApkMimeType)
            .AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
        context.StartActivity(install);
        return AppInstallStart.InstallerOpened;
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
            AppInfo.Current.VersionString);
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
