using MusicSync.AndroidApp.ViewModels;
#if ANDROID
using Microsoft.Extensions.DependencyInjection;
#endif

namespace MusicSync.AndroidApp.Views;

/// <summary>Resolved motion parameters for opening, closing, or snapping back the full-screen player.</summary>
public readonly record struct NowPlayingMotionPlan(bool Animate, uint DurationMs);

/// <summary>
/// Pure motion and swipe-dismissal policy for the full-screen player sheet.
/// Compiled into unit tests without MAUI dependencies.
/// </summary>
public static class NowPlayingMotionPolicy
{
    public const uint OpenDurationMs = 280;
    public const uint CloseDurationMs = 250;
    public const uint SnapBackDurationMs = 200;
    public const double MaxBackdropOpacity = 0.55;
    public const double MinDragDismissPx = 120;
    public const double DragDismissFraction = 0.25;
    public const double FastFlickDistancePx = 40;
    public const double FastFlickDeltaPx = 12;

    public static NowPlayingMotionPlan ForOpen(bool reducedMotion) =>
        reducedMotion ? new NowPlayingMotionPlan(false, 0) : new NowPlayingMotionPlan(true, OpenDurationMs);

    public static NowPlayingMotionPlan ForClose(bool reducedMotion) =>
        reducedMotion ? new NowPlayingMotionPlan(false, 0) : new NowPlayingMotionPlan(true, CloseDurationMs);

    public static NowPlayingMotionPlan ForSnapBack(bool reducedMotion) =>
        reducedMotion ? new NowPlayingMotionPlan(false, 0) : new NowPlayingMotionPlan(true, SnapBackDurationMs);

    public static double ClampDragOffset(double rawY) =>
        double.IsNaN(rawY) || double.IsInfinity(rawY) || rawY <= 0 ? 0 : rawY;

    public static double BackdropOpacity(double translationY, double pageHeight)
    {
        if (pageHeight <= 0 || double.IsNaN(pageHeight) || double.IsInfinity(pageHeight))
        {
            return MaxBackdropOpacity;
        }

        var progress = 1.0 - Math.Clamp(ClampDragOffset(translationY) / pageHeight, 0, 1);
        return MaxBackdropOpacity * progress;
    }

    public static bool ShouldDismissAfterDrag(double translationY, double pageHeight, double lastDeltaY)
    {
        var clamped = ClampDragOffset(translationY);
        var threshold = pageHeight > 0
            ? Math.Min(MinDragDismissPx, pageHeight * DragDismissFraction)
            : MinDragDismissPx;

        if (clamped >= threshold)
        {
            return true;
        }

        return clamped >= FastFlickDistancePx && lastDeltaY >= FastFlickDeltaPx;
    }
}

/// <summary>Navigation host abstraction so routing and reduced-motion choices can be unit tested without MAUI.</summary>
public interface IPlayerNavigationHost
{
    Task GoToAsync(string route, bool animate);

    Task OpenNowPlayingAsync(string route, bool animate);

    Task CloseNowPlayingAsync(string route, bool animate);

    Task OpenQueueAsync(string route, bool animate);
}

/// <summary>Player navigation through Shell (playlist detail, search, full-screen now playing, and queue).</summary>
public sealed class ShellPlayerNavigator : IPlayerNavigator
{
    public const string PlaylistRoute = "PlaylistDetail";
    public const string SearchRoute = "PlayerSearch";
    public const string NowPlayingRoute = "NowPlaying";
    public const string CloseNowPlayingRoute = "..";
    public const string QueueRoute = "PlayerQueue";

    private readonly IPlayerNavigationHost _host;
    private readonly Func<bool> _isReducedMotion;
    private bool _isNowPlayingOpen;

    public ShellPlayerNavigator(IPlayerNavigationHost host, Func<bool>? isReducedMotion = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _isReducedMotion = isReducedMotion ?? (() => false);
    }

#if ANDROID
    public ShellPlayerNavigator()
        : this(new MauiShellNavigationHost(), IsSystemReducedMotionEnabled)
    {
    }
#endif

    public bool IsReducedMotion => _isReducedMotion();

    public NowPlayingMotionPlan GetOpenMotionPlan() => NowPlayingMotionPolicy.ForOpen(IsReducedMotion);

    public NowPlayingMotionPlan GetCloseMotionPlan() => NowPlayingMotionPolicy.ForClose(IsReducedMotion);

    public NowPlayingMotionPlan GetSnapBackMotionPlan() => NowPlayingMotionPolicy.ForSnapBack(IsReducedMotion);

    public Task OpenPlaylistAsync(string playlistId) =>
        _host.GoToAsync($"{PlaylistRoute}?id={Uri.EscapeDataString(playlistId)}", animate: !IsReducedMotion);

    public Task OpenSearchAsync() =>
        _host.GoToAsync(SearchRoute, animate: !IsReducedMotion);

    public async Task OpenNowPlayingAsync()
    {
        if (_isNowPlayingOpen)
        {
            return;
        }

        _isNowPlayingOpen = true;
        try
        {
            await _host.OpenNowPlayingAsync(NowPlayingRoute, animate: !IsReducedMotion);
        }
        catch
        {
            _isNowPlayingOpen = false;
            throw;
        }
    }

    public async Task CloseNowPlayingAsync()
    {
        try
        {
            await _host.CloseNowPlayingAsync(CloseNowPlayingRoute, animate: !IsReducedMotion);
        }
        finally
        {
            _isNowPlayingOpen = false;
        }
    }

    public Task OpenQueueAsync() =>
        _host.OpenQueueAsync(QueueRoute, animate: !IsReducedMotion);

    public void NotifyNowPlayingClosed() => _isNowPlayingOpen = false;

#if ANDROID
    public static void RegisterRoutes()
    {
        Routing.RegisterRoute(PlaylistRoute, typeof(PlaylistDetailPage));
        Routing.RegisterRoute(SearchRoute, typeof(SearchPage));
        Routing.RegisterRoute(NowPlayingRoute, typeof(NowPlayingPage));
        Routing.RegisterRoute(QueueRoute, typeof(QueuePage));
    }

    private static bool IsSystemReducedMotionEnabled()
    {
        try
        {
            if (!Android.Animation.ValueAnimator.AreAnimatorsEnabled())
            {
                return true;
            }

            var resolver = Android.App.Application.Context?.ContentResolver;
            if (resolver is null)
            {
                return false;
            }

            var scale = Android.Provider.Settings.Global.GetFloat(
                resolver,
                Android.Provider.Settings.Global.AnimatorDurationScale,
                1.0f);
            return scale <= 0f;
        }
        catch
        {
            return false;
        }
    }

    private sealed class MauiShellNavigationHost : IPlayerNavigationHost
    {
        public Task GoToAsync(string route, bool animate) =>
            MainThread.InvokeOnMainThreadAsync(async () =>
            {
                if (Shell.Current is { } shell)
                {
                    await shell.GoToAsync(route, animate);
                }
            });

        public Task OpenNowPlayingAsync(string route, bool animate) =>
            MainThread.InvokeOnMainThreadAsync(async () =>
            {
                if (Shell.Current is not { } shell)
                {
                    return;
                }

                if (shell.Navigation.ModalStack.OfType<NowPlayingPage>().Any())
                {
                    return;
                }

                var services = IPlatformApplication.Current?.Services;
                var page = services?.GetService<NowPlayingPage>();
                if (page is null)
                {
                    await shell.GoToAsync(route, animate);
                    return;
                }

                page.PrepareForOpen(animate);
                await shell.Navigation.PushModalAsync(page, animated: false);
            });

        public Task CloseNowPlayingAsync(string route, bool animate) =>
            MainThread.InvokeOnMainThreadAsync(async () =>
            {
                if (Shell.Current is not { } shell)
                {
                    return;
                }

                if (shell.Navigation.ModalStack.LastOrDefault() is NowPlayingPage page)
                {
                    await page.CloseAsync();
                    return;
                }

                await shell.GoToAsync(route, animate);
            });

        public Task OpenQueueAsync(string route, bool animate) =>
            MainThread.InvokeOnMainThreadAsync(async () =>
            {
                if (Shell.Current is not { } shell)
                {
                    return;
                }

                if (shell.Navigation.ModalStack.OfType<NowPlayingPage>().Any())
                {
                    var services = IPlatformApplication.Current?.Services;
                    var queuePage = services?.GetService<QueuePage>();
                    if (queuePage is not null)
                    {
                        var nav = new NavigationPage(queuePage)
                        {
                            BarBackgroundColor = Color.FromArgb("#0D0D0D"),
                            BarTextColor = Color.FromArgb("#F5F5F5")
                        };
                        var closeItem = new ToolbarItem
                        {
                            Text = "\u2715",
                            Order = ToolbarItemOrder.Primary
                        };
                        closeItem.Clicked += async (_, _) =>
                        {
                            if (shell.Navigation.ModalStack.LastOrDefault() == nav)
                            {
                                await shell.Navigation.PopModalAsync(animated: animate);
                            }
                        };
                        queuePage.ToolbarItems.Add(closeItem);
                        await shell.Navigation.PushModalAsync(nav, animated: animate);
                        return;
                    }
                }

                await shell.GoToAsync(route, animate);
            });
    }
#endif
}
