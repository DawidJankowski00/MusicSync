using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Hosting;

namespace MusicSync.AndroidApp.Playback;

/// <summary>
/// Przy starcie procesu przywraca zapamiętaną kolejkę i pozycję (wstrzymane — bez włączania dźwięku).
/// </summary>
public sealed class PlaybackRestoreInitializer : IMauiInitializeService
{
    public void Initialize(IServiceProvider services)
    {
        var controller = services.GetRequiredService<AndroidPlaybackController>();
        // Bez czekania: odczyt biblioteki z MediaStore nie może opóźniać pierwszego ekranu.
        _ = Task.Run(() => controller.RestoreAsync());
    }
}
