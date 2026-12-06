using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp;

/// <summary>
/// Główna powłoka nawigacyjna z dolnym paskiem trzech zakładek oraz przekierowaniem
/// intencji „Udostępnij” ze Spotify do zakładki „Dodaj playlistę”.
/// </summary>
public partial class AppShell : Shell
{
    private readonly IShareLinkInbox _inbox;

    public AppShell()
    {
        InitializeComponent();
        _inbox = IPlatformApplication.Current?.Services?.GetService<IShareLinkInbox>()
                 ?? ShareLinkInbox.Current;
        _inbox.LinkReceived += OnShareLinkReceived;
        Loaded += OnShellLoaded;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        NavigateToAddPlaylistIfPending();
    }

    private void OnShellLoaded(object? sender, EventArgs e) =>
        NavigateToAddPlaylistIfPending();

    private void OnShareLinkReceived(object? sender, string url) =>
        MainThread.BeginInvokeOnMainThread(() => _ = SwitchToAddPlaylistAsync());

    private void NavigateToAddPlaylistIfPending()
    {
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
