#if ANDROID
using Android.App;
using Android.Content;
using Android.Runtime;
using AndroidX.Work;
using Java.Util.Concurrent;
using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Zadanie WorkManager: raz dziennie aktualizuje playlisty (<see cref="PlaylistAutoUpdateRunner"/>).
/// Stała nazwa klasy Javy, bo WorkManager zapamiętuje ją w swojej bazie między aktualizacjami aplikacji.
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
            // Proces uruchomiony przez WorkManager też przechodzi przez MainApplication.OnCreate, więc kontener MAUI jest gotowy.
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

            // Worker.DoWork działa na wątku tła WorkManagera; usługa używa ConfigureAwait(false), więc czekanie jest bezpieczne.
            var outcome = runner.RunAsync(_stopped.Token).GetAwaiter().GetResult();
            return outcome == PlaylistAutoUpdateOutcome.PcUnavailable ? Result.InvokeRetry() : Result.InvokeSuccess();
        }
        catch (OperationCanceledException)
        {
            // System zatrzymał zadanie (limit czasu, brak sieci): pobrane utwory są już w indeksie, reszta przy ponowieniu.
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

/// <summary>Okresowe zadanie WorkManager: raz dziennie, gdy jest jakakolwiek sieć (Q5: bez warunku Wi-Fi i ładowania).</summary>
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

        // UPDATE: kolejne starty aplikacji nie przesuwają terminu (zostaje czas pierwszego zaplanowania), a zmiana
        // warunków w nowej wersji aplikacji trafia do już zaplanowanego zadania.
        workManager.EnqueueUniquePeriodicWork(PlaylistSchedule.UniqueWorkName, ExistingPeriodicWorkPolicy.Update!, (PeriodicWorkRequest)request);
    }
}

/// <summary>Powiadomienie o zmianach po automatycznej aktualizacji (osobny kanał, żeby dało się go wyciszyć).</summary>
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
            var channel = new NotificationChannel(ChannelId, "Zmiany w playlistach", NotificationImportance.Default)
            {
                Description = "Nowe i usunięte utwory po automatycznej aktualizacji playlist",
            };
            manager.CreateNotificationChannel(channel);
        }

        var builder = new Notification.Builder(context, ChannelId)
            .SetContentTitle(title)
            .SetContentText(text)
            .SetStyle(new Notification.BigTextStyle().BigText(text))
            .SetSmallIcon(Android.Resource.Drawable.StatSysDownloadDone)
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
