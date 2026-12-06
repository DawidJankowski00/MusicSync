using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Views;

/// <summary>Ekran główny; view-model i orkiestrator są singletonami z DI, więc lista zadań przeżywa ponowne utworzenie strony.</summary>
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

/// <summary>Platforma MAUI dla ekranu głównego: schowek, gaszenie ekranu, wątek UI.</summary>
public sealed class MauiMainPlatform : IMainPlatform
{
    public Task<string?> ReadClipboardAsync() =>
        Clipboard.Default.HasText ? Clipboard.Default.GetTextAsync() : Task.FromResult<string?>(null);

    public void SetKeepScreenOn(bool keepOn) =>
        MainThread.BeginInvokeOnMainThread(() => DeviceDisplay.Current.KeepScreenOn = keepOn);

    public void RunOnUiThread(Action action) =>
        MainThread.BeginInvokeOnMainThread(action);
}
