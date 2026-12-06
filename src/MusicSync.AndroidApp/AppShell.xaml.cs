using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp;

/// <summary>
/// Główna powłoka nawigacyjna z dolnym paskiem trzech zakładek oraz przekierowaniem
/// intencji „Udostępnij” ze Spotify do zakładki „Dodaj playlistę”.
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
            // Nie zdejmujemy PendingUrl tutaj — zrobi to MainViewModel po otwarciu zakładki Dodaj playlistę.
            await GoToAsync("//MainPage");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AppShell share navigation: {ex.Message}");
        }
    }
}
