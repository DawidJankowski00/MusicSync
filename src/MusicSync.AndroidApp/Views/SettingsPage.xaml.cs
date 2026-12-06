using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Views;

public partial class SettingsPage : ContentPage
{
    private readonly SettingsViewModel _viewModel;

    public SettingsPage()
    {
        InitializeComponent();
        MiniPlayerView.AttachTo(this);
        _viewModel = new SettingsViewModel(
            new MauiSettingsStore(),
            new SyncApiClient(SettingsHttpClients.CreateForHealth()),
            new SyncApiClient(SettingsHttpClients.CreateForToolsUpdate()));
        BindingContext = _viewModel;
#if ANDROID
        _autoUpdate = new PlaylistScheduleSettingsViewModel(
            new PreferencesPlaylistScheduleStore(),
            new WorkManagerPlaylistScheduler(Android.App.Application.Context));
        AutoUpdateSection.BindingContext = _autoUpdate;
#else
        AutoUpdateSection.IsVisible = false;
#endif
    }

#if ANDROID
    private readonly PlaylistScheduleSettingsViewModel _autoUpdate;
#endif

    protected override async void OnAppearing()
    {
        base.OnAppearing();
#if ANDROID
        _autoUpdate.Load();
#endif
        await _viewModel.LoadAsync();
    }

    private async void OnSaveClicked(object? sender, EventArgs e) =>
        await _viewModel.SaveAsync();

    private async void OnTestConnectionClicked(object? sender, EventArgs e) =>
        await _viewModel.TestConnectionAsync();

    private async void OnUpdateToolsClicked(object? sender, EventArgs e) =>
        await _viewModel.UpdateToolsAsync();
}
