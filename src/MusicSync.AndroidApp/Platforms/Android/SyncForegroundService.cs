#if ANDROID
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
#endif

using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Notification state shown by ForegroundService during active transfers.
/// </summary>
public sealed record SyncNotificationState(
    string Title,
    string Text,
    int Progress,
    int MaxProgress,
    bool IsIndeterminate);

/// <summary>
/// Control contract for the foreground sync service (uses a no-op stub outside Android in tests).
/// </summary>
public interface ISyncForegroundService
{
    void StartOrUpdate(SyncNotificationState state);

    void Stop();
}

/// <summary>
/// No-op foreground service adapter used by default in unit tests without Android.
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
/// Notification channel constants and pure progress formatting for Android's notification shade.
/// </summary>
public static class SyncNotificationFormatter
{
    public const string ChannelId = "musicsync_transfers";
    public static string ChannelName => Sync.ForegroundChannelName;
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
            ? Sync.ForegroundTitleSingle
            : Text.Format(Sync.ForegroundTitleMultiple, active.Count);

        var totalFiles = active.Sum(job => Math.Max(0, job.TotalFiles));
        var completedFiles = active.Sum(job =>
            Math.Max(0, job.SavedFiles) + Math.Max(0, job.SkippedFiles) + Math.Max(0, job.FailedFiles));

        if (totalFiles > 0)
        {
            var clampedCompleted = Math.Clamp(completedFiles, 0, totalFiles);
            var text = Text.Format(Sync.ForegroundProgressText, clampedCompleted, totalFiles);
            return new SyncNotificationState(title, text, clampedCompleted, totalFiles, IsIndeterminate: false);
        }

        var fallbackText = active.Count == 1 && !string.IsNullOrWhiteSpace(active[0].LastMessage)
            ? active[0].LastMessage!
            : Sync.ForegroundPreparingText;

        return new SyncNotificationState(title, fallbackText, Progress: 0, MaxProgress: 0, IsIndeterminate: true);
    }
}

/// <summary>
/// Command kind passed to <see cref="SyncForegroundService"/> in the intent.
/// </summary>
public enum SyncForegroundCommand
{
    StartOrUpdate,
    Stop
}

/// <summary>
/// Resolves foreground service intent actions. Stopping must go through
/// <see cref="SyncNotificationFormatter.ActionStop"/> and <c>StartForegroundService</c>: Android requires
/// any service started via <c>StartForegroundService</c> to call <c>startForeground</c> before stopping,
/// otherwise the OS kills the process with <c>ForegroundServiceDidNotStartInTimeException</c>.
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
/// Foreground dataSync service keeping downloads and file writes alive while the screen is off.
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
            // Android requires startForeground after StartForegroundService even when stopping immediately;
            // otherwise the system kills the app with ForegroundServiceDidNotStartInTimeException.
            EnsureNotificationChannel();
            var stopNotification = BuildNotification(new SyncNotificationState(
                "MusicSync",
                Sync.ForegroundStoppingText,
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

        // API 29+ (SupportedOSPlatformVersion=29.0): explicit dataSync type required by manifest.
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
            string.IsNullOrWhiteSpace(title) ? Sync.ForegroundTitleSingle : title,
            string.IsNullOrWhiteSpace(text) ? Sync.ForegroundRunningFallback : text,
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
            Description = Sync.ForegroundChannelDescription,
        };
        channel.SetShowBadge(false);
        manager.CreateNotificationChannel(channel);
    }

    private Notification BuildNotification(SyncNotificationState state)
    {
        var builder = new Notification.Builder(this, SyncNotificationFormatter.ChannelId)
            .SetContentTitle(state.Title)
            .SetContentText(state.Text)
            .SetSmallIcon(Resource.Drawable.ic_stat_musicsync)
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
/// Requests POST_NOTIFICATIONS permission on Android 13+ (API 33+) so the ForegroundService notification is visible.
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
/// Android implementation of the foreground service controller.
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
            // Stop through the same path as start: service gets ActionStop, calls startForeground,
            // and only then stops itself. Calling StopService right after start killed the app.
            _context.StartForegroundService(intent);
        }
        catch (ForegroundServiceStartNotAllowedException)
        {
            // Android 12+: foreground service start is disallowed from background. If not running,
            // StopService is a no-op; if running, it stops without hitting the OS restriction.
            _context.StopService(new Intent(_context, typeof(SyncForegroundService)));
        }
    }
}
#endif
