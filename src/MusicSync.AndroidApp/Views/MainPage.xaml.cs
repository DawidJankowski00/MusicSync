using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;
using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Services.Player;
using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Views;

/// <summary>Main screen; view-model and orchestrator are DI singletons, so the job list survives page recreation.</summary>
public partial class MainPage : ContentPage
{
    private readonly MainViewModel _viewModel;
    private readonly PlaylistUpdateService _playlistUpdates;
    private readonly IPlaybackController _player;

    public MainPage(MainViewModel viewModel, PlaylistUpdateService playlistUpdates, IPlaybackController player)
    {
        InitializeComponent();
        MiniPlayerView.AttachTo(this);
        _viewModel = viewModel;
        _playlistUpdates = playlistUpdates;
        _player = player;
        BindingContext = _viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.OnAppearingAsync();
    }

    private async void OnPasteClicked(object? sender, EventArgs e) =>
        await _viewModel.PasteFromClipboardAsync();

    private async void OnSubmitClicked(object? sender, EventArgs e) =>
        await _viewModel.SubmitAsync();

    private async void OnCancelJobClicked(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is MainJobItem item)
        {
            await _viewModel.CancelJobAsync(item.JobId);
        }
    }

    private async void OnUpdatePlaylistsClicked(object? sender, EventArgs e) =>
        await _viewModel.UpdatePlaylistsAsync();

    private async void OnDeletePlaylistClicked(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is MainPlaylistItem item)
        {
            // The result message reaches the screen through the service status (PlaylistStatus).
            await PlaylistDeleteDialog.RunAsync(this, _playlistUpdates, _player, item.Url);
        }
    }
}

/// <summary>
/// The "Delete playlist" dialog shared by the Add playlist tab and the playlist view: the playlist name and the
/// choice whether its tracks that are in no other playlist go too (keeping them is the first option).
/// </summary>
internal static class PlaylistDeleteDialog
{
    public static async Task<PlaylistDeletionResult?> RunAsync(
        Page page,
        PlaylistUpdateService playlistUpdates,
        IPlaybackController player,
        string playlistUrl)
    {
        try
        {
            var playing = player.Status.Queue.Select(t => t.TrackId).ToList();
            return await playlistUpdates.DeleteWithConfirmationAsync(
                playlistUrl,
                plan => MainThread.InvokeOnMainThreadAsync(() => AskAsync(page, plan)),
                playing);
        }
        catch (Exception ex)
        {
            await page.DisplayAlertAsync(
                Sync.PlaylistDeleteAction,
                Text.Format(Sync.PlaylistDeleteFailed, playlistUrl, ex.Message),
                Sync.PlaylistDeleteClose);
            return null;
        }
    }

    private static async Task<bool?> AskAsync(Page page, PlaylistDeletionPlan plan)
    {
        var name = string.IsNullOrWhiteSpace(plan.Playlist.Name) ? plan.Playlist.Url : plan.Playlist.Name;
        var keepTracks = Sync.PlaylistDeleteKeepTracks;
        var withTracks = plan.TracksToDelete.Count > 0
            ? Text.Format(Sync.PlaylistDeleteWithTracks, plan.TracksToDelete.Count)
            : null;
        string[] buttons = withTracks is null ? [keepTracks] : [keepTracks, withTracks];
        var choice = await page.DisplayActionSheetAsync(
            Text.Format(Sync.PlaylistDeleteTitle, name),
            Common.Cancel,
            null,
            buttons);
        return choice == keepTracks ? false
            : withTracks is not null && choice == withTracks ? true
            : null;
    }
}

/// <summary>MAUI platform adapter for the main screen: clipboard, keep-screen-on, UI thread.</summary>
public sealed class MauiMainPlatform : IMainPlatform
{
    public Task<string?> ReadClipboardAsync() =>
        Clipboard.Default.HasText ? Clipboard.Default.GetTextAsync() : Task.FromResult<string?>(null);

    public void SetKeepScreenOn(bool keepOn) =>
        MainThread.BeginInvokeOnMainThread(() => DeviceDisplay.Current.KeepScreenOn = keepOn);

    public void RunOnUiThread(Action action) =>
        MainThread.BeginInvokeOnMainThread(action);
}
