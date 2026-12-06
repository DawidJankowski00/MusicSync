using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Views;

/// <summary>Nawigacja odtwarzacza przez Shell: widok playlisty, wyszukiwarka i pełny ekran utworu.</summary>
public sealed class ShellPlayerNavigator : IPlayerNavigator
{
    public const string PlaylistRoute = "PlaylistDetail";
    public const string SearchRoute = "PlayerSearch";
    public const string NowPlayingRoute = "NowPlaying";
    public const string QueueRoute = "PlayerQueue";

    public static void RegisterRoutes()
    {
        Routing.RegisterRoute(PlaylistRoute, typeof(PlaylistDetailPage));
        Routing.RegisterRoute(SearchRoute, typeof(SearchPage));
        Routing.RegisterRoute(NowPlayingRoute, typeof(NowPlayingPage));
        Routing.RegisterRoute(QueueRoute, typeof(QueuePage));
    }

    public Task OpenPlaylistAsync(string playlistId) =>
        GoAsync($"{PlaylistRoute}?id={Uri.EscapeDataString(playlistId)}");

    public Task OpenSearchAsync() => GoAsync(SearchRoute);

    public Task OpenNowPlayingAsync() => GoAsync(NowPlayingRoute);

    private static Task GoAsync(string route) =>
        MainThread.InvokeOnMainThreadAsync(async () =>
        {
            if (Shell.Current is { } shell)
            {
                await shell.GoToAsync(route);
            }
        });
}
