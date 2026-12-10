using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Views;

/// <summary>Main screen; view-model and orchestrator are DI singletons, so the job list survives page recreation.</summary>
public partial class MainPage : ContentPage
{
    private readonly MainViewModel _viewModel;

    public MainPage(MainViewModel viewModel)
    {
        InitializeComponent();
        MiniPlayerView.AttachTo(this);
        _viewModel = viewModel;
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

    private async void OnUpdatePlaylistsClicked(object? sender, EventArgs e) =>
        await _viewModel.UpdatePlaylistsAsync();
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
