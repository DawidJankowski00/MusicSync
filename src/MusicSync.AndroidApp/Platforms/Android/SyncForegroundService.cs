#if ANDROID
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
#endif

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Dane powiadomienia wyświetlanego przez ForegroundService podczas aktywnych transferów.
/// </summary>
public sealed record SyncNotificationState(
    string Title,
    string Text,
    int Progress,
    int MaxProgress,
    bool IsIndeterminate);

/// <summary>
/// Kontrakt sterowania usługą pierwszego planu synchronizacji (poza Androidem używa no-op w testach).
/// </summary>
public interface ISyncForegroundService
{
    void StartOrUpdate(SyncNotificationState state);

    void Stop();
}

/// <summary>
/// Pusty adapter usługi pierwszego planu używany domyślnie w testach jednostkowych bez środowiska Android.
/// </summary>
public sealed class NullSyncForegroundService : ISyncForegroundService
{
    public static NullSyncForegroundService Instance { get; } = new();

    private NullSyncForegroundService()
    {
    }

    public void StartOrUpdate(SyncNotificationState state)
    {
    }

    public void Stop()
    {
    }
}

/// <summary>
/// Stałe kanału powiadomień oraz czyste formatowanie postępu dla paska powiadomień Androida.
/// </summary>
public static class SyncNotificationFormatter
{
    public const string ChannelId = "musicsync_transfers";
    public const string ChannelName = "Pobieranie muzyki";
    public const int NotificationId = 1601;

    public const string ActionStartOrUpdate = "com.musicsync.app.action.START_OR_UPDATE_SYNC";
    public const string ActionStop = "com.musicsync.app.action.STOP_SYNC";
    public const string ExtraTitle = "extra_title";
    public const string ExtraText = "extra_text";
    public const string ExtraProgress = "extra_progress";
    public const string ExtraMaxProgress = "extra_max_progress";
    public const string ExtraIsIndeterminate = "extra_is_indeterminate";

    public static SyncNotificationState? Format(IReadOnlyList<SyncJobSnapshot> jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);

        var active = jobs.Where(job => job.IsActive).ToList();
        if (active.Count == 0)
        {
            return null;
        }

        var title = active.Count == 1
            ? "MusicSync — pobieranie"
            : $"MusicSync — {active.Count} aktywne zadania";

        var totalFiles = active.Sum(job => Math.Max(0, job.TotalFiles));
        var completedFiles = active.Sum(job =>
            Math.Max(0, job.SavedFiles) + Math.Max(0, job.SkippedFiles) + Math.Max(0, job.FailedFiles));

        if (totalFiles > 0)
        {
            var clampedCompleted = Math.Clamp(completedFiles, 0, totalFiles);
            var text = $"Pobrano {clampedCompleted}/{totalFiles} utworów";
            return new SyncNotificationState(title, text, clampedCompleted, totalFiles, IsIndeterminate: false);
        }

        var fallbackText = active.Count == 1 && !string.IsNullOrWhiteSpace(active[0].LastMessage)
            ? active[0].LastMessage!
            : "Przygotowanie pobierania...";

        return new SyncNotificationState(title, fallbackText, Progress: 0, MaxProgress: 0, IsIndeterminate: true);
    }
}

/// <summary>
/// Rodzaj polecenia przekazywanego do <see cref="SyncForegroundService"/> w intencji.
/// </summary>
public enum SyncForegroundCommand
{
    StartOrUpdate,
    Stop
}

/// <summary>
/// Wybór akcji intencji usługi pierwszego planu. Zatrzymanie musi iść przez
/// <see cref="SyncNotificationFormatter.ActionStop"/> i <c>StartForegroundService</c>: Android wymaga,
/// żeby usługa uruchomiona przez <c>StartForegroundService</c> zdążyła wywołać <c>startForeground</c>,
/// zanim zostanie zatrzymana — inaczej zamyka aplikację wyjątkiem
/// <c>ForegroundServiceDidNotStartInTimeException</c>.
/// </summary>
public static class SyncForegroundIntents
{
    public static SyncForegroundCommand CommandFromAction(string? action) =>
        string.Equals(action, SyncNotificationFormatter.ActionStop, StringComparison.Ordinal)
            ? SyncForegroundCommand.Stop
            : SyncForegroundCommand.StartOrUpdate;
}

#if ANDROID
/// <summary>
/// Usługa pierwszego planu typu dataSync utrzymująca pobieranie i zapis utworów przy wygaszonym ekranie.
/// </summary>
[Service(
    Name = "com.musicsync.app.SyncForegroundService",
    Exported = false,
    ForegroundServiceType = ForegroundService.TypeDataSync)]
public sealed class SyncForegroundService : Service
{
    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (SyncForegroundIntents.CommandFromAction(intent?.Action) == SyncForegroundCommand.Stop)
        {
            // Android wymaga startForeground po StartForegroundService, nawet gdy usługa zaraz się zatrzymuje.
            // Bez tego system zabija aplikację wyjątkiem ForegroundServiceDidNotStartInTimeException.
            EnsureNotificationChannel();
            var stopNotification = BuildNotification(new SyncNotificationState(
                "MusicSync",
                "Kończenie synchronizacji...",
                Progress: 0,
                MaxProgress: 0,
                IsIndeterminate: true));
            StartForeground(SyncNotificationFormatter.NotificationId, stopNotification, ForegroundService.TypeDataSync);
            StopForeground(StopForegroundFlags.Remove);
            StopSelf(startId);
            return StartCommandResult.NotSticky;
        }

        EnsureNotificationChannel();
        var state = ReadStateFromIntent(intent);
        var notification = BuildNotification(state);

        // API 29+ (SupportedOSPlatformVersion=29.0): jawne zgłoszenie typu dataSync zgodnie z manifestem.
        StartForeground(SyncNotificationFormatter.NotificationId, notification, ForegroundService.TypeDataSync);
        return StartCommandResult.NotSticky;
    }

    public override void OnTimeout(int startId, ForegroundService fgsType)
    {
        StopForeground(StopForegroundFlags.Remove);
        StopSelf(startId);
    }

    public override void OnDestroy()
    {
        StopForeground(StopForegroundFlags.Remove);
        base.OnDestroy();
    }

    private static SyncNotificationState ReadStateFromIntent(Intent? intent)
    {
        var title = intent?.GetStringExtra(SyncNotificationFormatter.ExtraTitle);
        var text = intent?.GetStringExtra(SyncNotificationFormatter.ExtraText);
        var progress = intent?.GetIntExtra(SyncNotificationFormatter.ExtraProgress, 0) ?? 0;
        var maxProgress = intent?.GetIntExtra(SyncNotificationFormatter.ExtraMaxProgress, 0) ?? 0;
        var isIndeterminate = intent?.GetBooleanExtra(SyncNotificationFormatter.ExtraIsIndeterminate, true) ?? true;

        return new SyncNotificationState(
            string.IsNullOrWhiteSpace(title) ? "MusicSync — pobieranie" : title,
            string.IsNullOrWhiteSpace(text) ? "Synchronizacja w toku..." : text,
            Math.Max(0, progress),
            Math.Max(0, maxProgress),
            isIndeterminate);
    }

    private void EnsureNotificationChannel()
    {
        var manager = GetSystemService(NotificationService) as NotificationManager;
        if (manager is null || manager.GetNotificationChannel(SyncNotificationFormatter.ChannelId) is not null)
        {
            return;
        }

        var channel = new NotificationChannel(
            SyncNotificationFormatter.ChannelId,
            SyncNotificationFormatter.ChannelName,
            NotificationImportance.Low)
        {
            Description = "Postęp pobierania i zapisu muzyki w tle",
        };
        channel.SetShowBadge(false);
        manager.CreateNotificationChannel(channel);
    }

    private Notification BuildNotification(SyncNotificationState state)
    {
        var builder = new Notification.Builder(this, SyncNotificationFormatter.ChannelId)
            .SetContentTitle(state.Title)
            .SetContentText(state.Text)
            .SetSmallIcon(Android.Resource.Drawable.StatSysDownload)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetCategory(Notification.CategoryProgress);

        if (state.IsIndeterminate)
        {
            builder.SetProgress(0, 0, true);
        }
        else
        {
            builder.SetProgress(state.MaxProgress, state.Progress, false);
        }

        var launchIntent = PackageManager?.GetLaunchIntentForPackage(PackageName ?? string.Empty);
        if (launchIntent is not null)
        {
            launchIntent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
            var pendingIntent = PendingIntent.GetActivity(
                this,
                0,
                launchIntent,
                PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
            builder.SetContentIntent(pendingIntent);
        }

        return builder.Build();
    }
}

/// <summary>
/// Prosi o uprawnienie POST_NOTIFICATIONS na Androidzie 13+ (API 33+), żeby powiadomienie ForegroundService było widoczne.
/// </summary>
public static class NotificationPermissionHelper
{
    public const int RequestCode = 1602;

    public static void RequestIfNeeded(Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);

        if (!OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            return;
        }

        const string permission = Android.Manifest.Permission.PostNotifications;
        if (activity.CheckSelfPermission(permission) == Permission.Granted)
        {
            return;
        }

        activity.RequestPermissions([permission], RequestCode);
    }
}

/// <summary>
/// Implementacja kontrolera usługi pierwszego planu używająca kontekstu Androida.
/// </summary>
public sealed class AndroidSyncForegroundService : ISyncForegroundService
{
    private readonly Context _context;

    public AndroidSyncForegroundService(Context context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public void StartOrUpdate(SyncNotificationState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var intent = new Intent(_context, typeof(SyncForegroundService));
        intent.SetAction(SyncNotificationFormatter.ActionStartOrUpdate);
        intent.PutExtra(SyncNotificationFormatter.ExtraTitle, state.Title);
        intent.PutExtra(SyncNotificationFormatter.ExtraText, state.Text);
        intent.PutExtra(SyncNotificationFormatter.ExtraProgress, state.Progress);
        intent.PutExtra(SyncNotificationFormatter.ExtraMaxProgress, state.MaxProgress);
        intent.PutExtra(SyncNotificationFormatter.ExtraIsIndeterminate, state.IsIndeterminate);

        _context.StartForegroundService(intent);
    }

    public void Stop()
    {
        var intent = new Intent(_context, typeof(SyncForegroundService));
        intent.SetAction(SyncNotificationFormatter.ActionStop);

        try
        {
            // Stop tą samą drogą co start: usługa dostaje intencję ActionStop, wywołuje startForeground
            // i dopiero potem się zatrzymuje. StopService tuż po starcie zabijało aplikację.
            _context.StartForegroundService(intent);
        }
        catch (ForegroundServiceStartNotAllowedException)
        {
            // Android 12+: z tła nie wolno uruchomić usługi pierwszego planu. Jeśli usługa nie działa,
            // StopService nic nie robi; jeśli działa, zatrzymuje ją bez łamania ograniczenia.
            _context.StopService(new Intent(_context, typeof(SyncForegroundService)));
        }
    }
}
#endif
