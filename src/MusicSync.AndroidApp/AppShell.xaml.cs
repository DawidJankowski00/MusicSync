using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp;

/// <summary>
/// Main navigation shell with the bottom bar of three tabs; a Spotify "Share" intent opens the
/// Add playlist tab.
/// </summary>
public partial class AppShell : Shell
{
    private readonly IShareLinkInbox _inbox;
    private bool _subscribed;
    private bool _initialPendingChecked;

    public AppShell()
    {
        InitializeComponent();
        _inbox = IPlatformApplication.Current?.Services?.GetService<IShareLinkInbox>()
                 ?? ShareLinkInbox.Current;
        _inbox.LinkReceived += OnShareLinkReceived;
        _subscribed = true;
        Loaded += OnShellLoaded;
        Unloaded += OnShellUnloaded;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        NavigateToAddPlaylistIfPending();
    }

    /// <summary>
    /// Back with nothing left to close (a tab root) moves the app to the background instead of closing its
    /// activity, like other music players. Closing the activity destroyed the window and its MAUI services, and
    /// the next start crashed with ObjectDisposedException (MS-87). Playback goes on in the media service either way.
    /// </summary>
    protected override bool OnBackButtonPressed()
    {
        if (base.OnBackButtonPressed())
        {
            return true;
        }

#if ANDROID
        if (Platform.CurrentActivity is { } activity)
        {
            activity.MoveTaskToBack(true);
            return true;
        }
#endif
        return false;
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        base.OnHandlerChanging(args);
        if (args.NewHandler is null)
        {
            Unsubscribe();
        }
    }

    private void OnShellLoaded(object? sender, EventArgs e) =>
        NavigateToAddPlaylistIfPending();

    private void OnShellUnloaded(object? sender, EventArgs e) =>
        Unsubscribe();

    private void Unsubscribe()
    {
        if (!_subscribed)
        {
            return;
        }

        _subscribed = false;
        _inbox.LinkReceived -= OnShareLinkReceived;
        Loaded -= OnShellLoaded;
        Unloaded -= OnShellUnloaded;
    }

    private void OnShareLinkReceived(object? sender, string url) =>
        MainThread.BeginInvokeOnMainThread(() => _ = SwitchToAddPlaylistAsync());

    private void NavigateToAddPlaylistIfPending()
    {
        if (_initialPendingChecked)
        {
            return;
        }

        _initialPendingChecked = true;
        if (_inbox.PendingUrl is not null)
        {
            _ = SwitchToAddPlaylistAsync();
        }
    }

    private async Task SwitchToAddPlaylistAsync()
    {
        try
        {
            // PendingUrl is not cleared here: MainViewModel does it once the Add playlist tab is open.
            await GoToAsync("//MainPage");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AppShell share navigation: {ex.Message}");
        }
    }
}
