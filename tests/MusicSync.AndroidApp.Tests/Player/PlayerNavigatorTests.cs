using MusicSync.AndroidApp.Views;

namespace MusicSync.AndroidApp.Tests.Player;

public sealed class PlayerNavigatorTests
{
    private sealed class RecordingNavigationHost : IPlayerNavigationHost
    {
        public List<(string Action, string Route, bool Animate)> Calls { get; } = [];
        public bool ThrowOnOpenNowPlaying { get; set; }

        public Task GoToAsync(string route, bool animate)
        {
            Calls.Add(("GoTo", route, animate));
            return Task.CompletedTask;
        }

        public Task OpenNowPlayingAsync(string route, bool animate)
        {
            if (ThrowOnOpenNowPlaying)
            {
                throw new InvalidOperationException("Navigation failed.");
            }

            Calls.Add(("OpenNowPlaying", route, animate));
            return Task.CompletedTask;
        }

        public Task CloseNowPlayingAsync(string route, bool animate)
        {
            Calls.Add(("CloseNowPlaying", route, animate));
            return Task.CompletedTask;
        }

        public Task OpenQueueAsync(string route, bool animate)
        {
            Calls.Add(("OpenQueue", route, animate));
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Open_and_close_now_playing_follow_reduced_motion_setting(bool reducedMotion, bool expectedAnimate)
    {
        var host = new RecordingNavigationHost();
        var navigator = new ShellPlayerNavigator(host, () => reducedMotion);

        await navigator.OpenNowPlayingAsync();
        await navigator.CloseNowPlayingAsync();

        Assert.Equal(
            [
                ("OpenNowPlaying", ShellPlayerNavigator.NowPlayingRoute, expectedAnimate),
                ("CloseNowPlaying", ShellPlayerNavigator.CloseNowPlayingRoute, expectedAnimate)
            ],
            host.Calls);
    }

    [Fact]
    public async Task Repeated_open_taps_are_ignored_until_closed()
    {
        var host = new RecordingNavigationHost();
        var navigator = new ShellPlayerNavigator(host, () => false);

        await navigator.OpenNowPlayingAsync();
        await navigator.OpenNowPlayingAsync();
        Assert.Single(host.Calls);

        navigator.NotifyNowPlayingClosed();
        await navigator.OpenNowPlayingAsync();
        Assert.Equal(2, host.Calls.Count);
    }

    [Fact]
    public async Task Failed_open_clears_open_guard_so_retry_succeeds()
    {
        var host = new RecordingNavigationHost { ThrowOnOpenNowPlaying = true };
        var navigator = new ShellPlayerNavigator(host, () => false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => navigator.OpenNowPlayingAsync());

        host.ThrowOnOpenNowPlaying = false;
        await navigator.OpenNowPlayingAsync();
        Assert.Single(host.Calls);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Playlist_search_and_queue_routes_preserve_paths_and_reduced_motion(bool reducedMotion, bool expectedAnimate)
    {
        var host = new RecordingNavigationHost();
        var navigator = new ShellPlayerNavigator(host, () => reducedMotion);

        await navigator.OpenPlaylistAsync("rock/100%");
        await navigator.OpenSearchAsync();
        await navigator.OpenQueueAsync();

        Assert.Equal(
            [
                ("GoTo", "PlaylistDetail?id=rock%2F100%25", expectedAnimate),
                ("GoTo", ShellPlayerNavigator.SearchRoute, expectedAnimate),
                ("OpenQueue", ShellPlayerNavigator.QueueRoute, expectedAnimate)
            ],
            host.Calls);
    }

    [Fact]
    public void Motion_plans_use_250_to_300_ms_normally_and_zero_under_reduced_motion()
    {
        Assert.True(NowPlayingMotionPolicy.ForOpen(false).Animate);
        Assert.InRange(NowPlayingMotionPolicy.ForOpen(false).DurationMs, 250u, 300u);
        Assert.True(NowPlayingMotionPolicy.ForClose(false).Animate);
        Assert.InRange(NowPlayingMotionPolicy.ForClose(false).DurationMs, 250u, 300u);

        Assert.Equal(new NowPlayingMotionPlan(false, 0), NowPlayingMotionPolicy.ForOpen(true));
        Assert.Equal(new NowPlayingMotionPlan(false, 0), NowPlayingMotionPolicy.ForClose(true));
        Assert.Equal(new NowPlayingMotionPlan(false, 0), NowPlayingMotionPolicy.ForSnapBack(true));
    }

    [Theory]
    [InlineData(-40, 0)]
    [InlineData(0, 0)]
    [InlineData(75, 75)]
    public void Drag_offset_clamps_upward_drags_at_zero(double rawY, double expected)
    {
        Assert.Equal(expected, NowPlayingMotionPolicy.ClampDragOffset(rawY));
    }

    [Theory]
    [InlineData(30, 800, 2, false)]   // Early release: snap back
    [InlineData(119, 800, 2, false)]  // Just under threshold, slow drag: snap back
    [InlineData(120, 800, 1, true)]   // Reached 120 px threshold: dismiss
    [InlineData(90, 320, 1, true)]    // Exceeded 25% of short screen (80 px): dismiss
    [InlineData(50, 800, 14, true)]   // Fast downward flick: dismiss
    public void Swipe_down_dismisses_at_threshold_or_flick_and_snaps_back_when_released_early(
        double translationY,
        double pageHeight,
        double lastDeltaY,
        bool expectedDismiss)
    {
        Assert.Equal(
            expectedDismiss,
            NowPlayingMotionPolicy.ShouldDismissAfterDrag(translationY, pageHeight, lastDeltaY));
    }

    [Fact]
    public void Backdrop_opacity_fades_proportionally_during_drag()
    {
        Assert.Equal(NowPlayingMotionPolicy.MaxBackdropOpacity, NowPlayingMotionPolicy.BackdropOpacity(0, 800), 3);
        Assert.Equal(NowPlayingMotionPolicy.MaxBackdropOpacity * 0.5, NowPlayingMotionPolicy.BackdropOpacity(400, 800), 3);
        Assert.Equal(0, NowPlayingMotionPolicy.BackdropOpacity(900, 800), 3);
    }
}
