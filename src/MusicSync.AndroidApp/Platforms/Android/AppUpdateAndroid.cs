using System.Globalization;
using System.Reflection;
using Android.App;
using Android.Content;
using Android.OS;
using MusicSync.AndroidApp.Services;
using AndroidUri = Android.Net.Uri;

namespace MusicSync.AndroidApp.AppUpdate;

/// <summary>
/// FileProvider tylko dla katalogu z pobranymi aktualizacjami (cache/app-updates). Instalator systemowy
/// dostaje jednorazowe prawo odczytu tego jednego pliku (FLAG_GRANT_READ_URI_PERMISSION).
/// </summary>
[ContentProvider([Authority], Exported = false, GrantUriPermissions = true)]
[MetaData("android.support.FILE_PROVIDER_PATHS", Resource = "@xml/app_update_paths")]
public sealed class AppUpdateFileProvider : AndroidX.Core.Content.FileProvider
{
    /// <summary>Stały, bo atrybut wymaga stałej; równy ApplicationId z csproj + „.appupdate”.</summary>
    public const string Authority = "com.musicsync.app.appupdate";
}

/// <summary>
/// Otwiera systemowe okno instalacji dla zweryfikowanego APK. Bez zgody „Instaluj nieznane aplikacje”
/// otwiera ekran tej zgody dla MusicSync — nigdy nie instaluje niczego bez potwierdzenia użytkownika.
/// </summary>
public sealed class AndroidAppUpdateInstaller(Context context) : IAppUpdateInstaller
{
    private const string ApkMimeType = "application/vnd.android.package-archive";

    public AppInstallStart Install(string apkPath)
    {
        var packageManager = context.PackageManager ?? throw new InvalidOperationException("Brak PackageManager.");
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

/// <summary>Powiadomienie „Dostępna nowa wersja” (osobny kanał, żeby dało się go wyciszyć).</summary>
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
            manager.CreateNotificationChannel(new NotificationChannel(ChannelId, "Aktualizacja aplikacji", NotificationImportance.Default)
            {
                Description = "Nowa wersja MusicSync w GitHub Releases",
            });
        }

        var text = "Otwórz Ustawienia → Aktualizacja aplikacji, żeby ją pobrać i zainstalować.";
        var builder = new Notification.Builder(context, ChannelId)
            .SetContentTitle($"MusicSync {version} jest dostępny")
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

/// <summary>Ustawienie i data ostatniego sprawdzenia w Preferences.</summary>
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

/// <summary>Złożenie usługi aktualizacji z elementów Androida i sprawdzenie przy starcie aplikacji.</summary>
public static class AppUpdateComposition
{
    /// <summary>Katalog w cache aplikacji (ten sam co w res/xml/app_update_paths.xml).</summary>
    public const string CacheSubdirectory = "app-updates";

    private static int _startupCheckStarted;

    // Jeden klient na proces; limit dotyczy czekania na nagłówki (pobieranie APK czyta treść strumieniem).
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

    /// <summary>Sprawdzenie w tle przy pierwszym starcie aktywności w procesie (usługa sama pilnuje „raz dziennie”).</summary>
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
                Android.Util.Log.Warn("MusicSyncAppUpdate", $"Sprawdzenie aktualizacji przy starcie: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// Adres fałszywego serwera wydań do testu ręcznego: tylko gdy build dostał
    /// <c>-p:AppUpdateApiBase=http://…</c> (wydania z GitHub Actions go nie mają, więc pytają api.github.com).
    /// </summary>
    private static string? ApiBaseOverride() =>
        typeof(AppUpdateComposition).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "AppUpdateApiBase")?.Value;
}
