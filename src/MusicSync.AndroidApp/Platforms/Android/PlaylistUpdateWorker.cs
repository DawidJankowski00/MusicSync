#if ANDROID
using Android.App;
using Android.Content;
using Android.Runtime;
using AndroidX.Work;
using Java.Util.Concurrent;
using MusicSync.AndroidApp.Resources.Strings;
using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// WorkManager task: updates playlists once a day (<see cref="PlaylistAutoUpdateRunner"/>).
/// Stable Java class name because WorkManager stores it in its database across app updates.
/// </summary>
[Register("com.musicsync.app.PlaylistUpdateWorker")]
public sealed class PlaylistUpdateWorker : Worker
{
    private readonly CancellationTokenSource _stopped = new();

    public PlaylistUpdateWorker(Context context, WorkerParameters workerParameters)
        : base(context, workerParameters)
    {
    }

    public override Result DoWork()
    {
        try
        {
            // Processes started by WorkManager still go through MainApplication.OnCreate, so the MAUI container is ready.
            var services = IPlatformApplication.Current?.Services;
            if (services is null)
            {
                return Result.InvokeRetry();
            }

            var runner = new PlaylistAutoUpdateRunner(
                services.GetRequiredService<ISettingsStore>(),
                services.GetRequiredService<ISyncApiClient>(),
                services.GetRequiredService<PlaylistUpdateService>(),
                new PreferencesPlaylistScheduleStore(),
                new AndroidPlaylistChangeNotifier(ApplicationContext));

            // Worker.DoWork runs on a WorkManager background thread; the service uses ConfigureAwait(false), so blocking is safe.
            var outcome = runner.RunAsync(_stopped.Token).GetAwaiter().GetResult();
            return outcome == PlaylistAutoUpdateOutcome.PcUnavailable ? Result.InvokeRetry() : Result.InvokeSuccess();
        }
        catch (OperationCanceledException)
        {
            // System stopped the worker (timeout, network loss): downloaded tracks are already indexed, and the retry
            // continues the job left running on the PC.
            return Result.InvokeRetry();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Playlist auto-update failed: {ex}");
            return Result.InvokeRetry();
        }
    }

    public override void OnStopped()
    {
        _stopped.Cancel();
        base.OnStopped();
    }
}

/// <summary>Periodic WorkManager job: once a day on any connected network (Q5: no Wi-Fi or charging constraint).</summary>
public sealed class WorkManagerPlaylistScheduler(Context context) : IPlaylistAutoUpdateScheduler
{
    public void Apply(bool enabled)
    {
        var workManager = WorkManager.GetInstance(context);
        if (!enabled)
        {
            workManager.CancelUniqueWork(PlaylistSchedule.UniqueWorkName);
            return;
        }

        var constraints = new Constraints.Builder()
            .SetRequiredNetworkType(NetworkType.Connected!)
            .Build();
        var request = new PeriodicWorkRequest.Builder(
                Java.Lang.Class.FromType(typeof(PlaylistUpdateWorker)),
                (long)PlaylistSchedule.Interval.TotalMinutes,
                TimeUnit.Minutes!)
            .SetConstraints(constraints)
            .SetBackoffCriteria(BackoffPolicy.Linear!, (long)PlaylistSchedule.RetryBackoff.TotalMinutes, TimeUnit.Minutes!)
            .Build();

        // UPDATE: subsequent launches do not shift the schedule (initial trigger time stays), while updated
        // constraints in new app versions apply to the already-enqueued job.
        workManager.EnqueueUniquePeriodicWork(PlaylistSchedule.UniqueWorkName, ExistingPeriodicWorkPolicy.Update!, (PeriodicWorkRequest)request);
    }
}

/// <summary>Notification for playlist changes after automatic updates (dedicated channel so users can mute it).</summary>
public sealed class AndroidPlaylistChangeNotifier(Context context) : IPlaylistChangeNotifier
{
    public const string ChannelId = "musicsync_playlist_changes";
    private const int NotificationId = 4102;

    public void NotifyChanges(string title, string text)
    {
        if (context.GetSystemService(Context.NotificationService) is not NotificationManager manager)
        {
            return;
        }

        if (manager.GetNotificationChannel(ChannelId) is null)
        {
            var channel = new NotificationChannel(ChannelId, Sync.PlaylistChangesChannelName, NotificationImportance.Default)
            {
                Description = Sync.PlaylistChangesChannelDescription,
            };
            manager.CreateNotificationChannel(channel);
        }

        var builder = new Notification.Builder(context, ChannelId)
            .SetContentTitle(title)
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
#endif
