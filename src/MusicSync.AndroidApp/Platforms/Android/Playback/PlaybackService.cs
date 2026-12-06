using Android.App;
using Android.Content;
using Android.Content.PM;
using AndroidX.Media3.Session;
using Microsoft.Extensions.DependencyInjection;
using AndroidLog = Android.Util.Log;

namespace MusicSync.AndroidApp.Playback;

/// <summary>
/// Usługa odtwarzania Media3: wystawia współdzielony ExoPlayer w sesji multimedialnej. Media3 sama pokazuje
/// powiadomienie multimedialne i sterowanie na ekranie blokady, przenosi usługę na pierwszy plan
/// (typ mediaPlayback) na czas grania i obsługuje przyciski słuchawek. MediaLibraryService (a nie zwykła
/// MediaSessionService), bo drzewo przeglądania dla Android Auto dopisze MS-45.
/// </summary>
[Service(Exported = true, ForegroundServiceType = ForegroundService.TypeMediaPlayback)]
[IntentFilter(["androidx.media3.session.MediaLibraryService", "androidx.media3.session.MediaSessionService"])]
public sealed class PlaybackService : MediaLibraryService
{
    private const string LogTag = "MusicSyncPlayback";

    private MediaLibrarySession? _session;
    private AndroidPlaybackController? _controller;

    public override void OnCreate()
    {
        base.OnCreate();

        _controller = IPlatformApplication.Current!.Services.GetRequiredService<AndroidPlaybackController>();
        var player = _controller.GetOrCreatePlayer();

        var builder = new MediaLibrarySession.Builder(this, player, new LibraryCallback());
        if (CreateOpenAppIntent() is { } openApp)
        {
            // Dotknięcie powiadomienia albo kafelka na ekranie blokady otwiera aplikację.
            builder.SetSessionActivity(openApp);
        }

        _session = builder.Build();
        // Sesja jest dodana od razu, więc powiadomienie działa też, gdy odtwarzanie włącza aplikacja
        // (a nie kontroler łączący się z usługą).
        AddSession(_session!);
    }

    public override MediaLibrarySession? OnGetSessionFromMediaLibraryService(MediaSession.ControllerInfo? controllerInfo) => _session;

    // Binding wymaga obu wariantów (Java ma jedną metodę z kowariantnym typem zwracanym).
    public override MediaSession? OnGetSession(MediaSession.ControllerInfo? controllerInfo) => _session;

    public override void OnTaskRemoved(Intent? rootIntent)
    {
        _ = _controller?.SaveSnapshotNowAsync();
        // Bez grania usługa nie ma po co żyć po zamknięciu aplikacji z listy ostatnich; muzyka gra dalej.
        if (_session?.Player is not { PlayWhenReady: true } || _session.Player.MediaItemCount == 0)
        {
            StopSelf();
        }
    }

    public override void OnDestroy()
    {
        try
        {
            _controller?.SaveSnapshotNowAsync();
        }
        catch (Exception ex)
        {
            AndroidLog.Warn(LogTag, $"Zapis kolejki przy zamykaniu usługi: {ex.Message}");
        }

        if (_session is not null)
        {
            RemoveSession(_session);
            // Odtwarzacz należy do kontrolera (żyje z procesem), więc zwalniamy tylko sesję.
            _session.Release();
            _session = null;
        }

        base.OnDestroy();
    }

    private PendingIntent? CreateOpenAppIntent()
    {
        var launch = PackageManager?.GetLaunchIntentForPackage(PackageName!);
        if (launch is null)
        {
            return null;
        }

        launch.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        return PendingIntent.GetActivity(this, 0, launch, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
    }

    /// <summary>
    /// Domyślne zachowanie Media3 (bez drzewa przeglądania) — dopisze je MS-45 (Android Auto).
    /// </summary>
    private sealed class LibraryCallback : Java.Lang.Object, MediaLibrarySession.ICallback
    {
    }
}
