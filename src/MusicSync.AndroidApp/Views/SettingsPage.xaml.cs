using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.ViewModels;
using MusicSync.AndroidApp.Resources.Strings;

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
            new SyncApiClient(SettingsHttpClients.CreateForToolsUpdate()),
            discovery: new ServerDiscovery());
        _viewModel.ApiKeyFocusRequested += (_, _) => ApiKeyEntry.Focus();
        BindingContext = _viewModel;
#if ANDROID
        _autoUpdate = new PlaylistScheduleSettingsViewModel(
            new PreferencesPlaylistScheduleStore(),
            new WorkManagerPlaylistScheduler(Android.App.Application.Context));
        AutoUpdateSection.BindingContext = _autoUpdate;
        _appUpdate = new AppUpdateSettingsViewModel(
            MusicSync.AndroidApp.AppUpdate.AppUpdateComposition.CreateService(Android.App.Application.Context),
            action => MainThread.BeginInvokeOnMainThread(action));
        AppUpdateSection.BindingContext = _appUpdate;
#else
        AutoUpdateSection.IsVisible = false;
        AppUpdateSection.IsVisible = false;
#endif
    }

#if ANDROID
    private readonly PlaylistScheduleSettingsViewModel _autoUpdate;
    private readonly AppUpdateSettingsViewModel _appUpdate;
#endif

    protected override async void OnAppearing()
    {
        base.OnAppearing();
#if ANDROID
        _autoUpdate.Load();
        _appUpdate.Load();
#endif
        await _viewModel.LoadAsync();
    }

    private async void OnScanQrClicked(object? sender, EventArgs e)
    {
        var status = await Permissions.CheckStatusAsync<Permissions.Camera>();
        if (status != PermissionStatus.Granted)
        {
            status = await Permissions.RequestAsync<Permissions.Camera>();
        }

        if (status != PermissionStatus.Granted)
        {
            _viewModel.ReportQrScanError(Settings.CameraPermissionNeeded);
            return;
        }

        var scanPage = new QrScanPage();
        await Navigation.PushModalAsync(scanPage);
        var scanned = await scanPage.ResultTask;
        if (scanned is not null)
        {
            await _viewModel.ApplyPairingCodeAsync(scanned);
        }
    }

    private async void OnFindServersClicked(object? sender, EventArgs e) =>
        await _viewModel.FindServersAsync();

    private void OnDiscoveredServerClicked(object? sender, EventArgs e)
    {
        if (sender is BindableObject { BindingContext: DiscoveredServer server })
        {
            _viewModel.SelectDiscoveredServer(server);
        }
    }

    private async void OnSaveClicked(object? sender, EventArgs e) =>
        await _viewModel.SaveAsync();

    private async void OnTestConnectionClicked(object? sender, EventArgs e) =>
        await _viewModel.TestConnectionAsync();

    private async void OnUpdateToolsClicked(object? sender, EventArgs e) =>
        await _viewModel.UpdateToolsAsync();

    private async void OnCheckAppUpdateClicked(object? sender, EventArgs e)
    {
#if ANDROID
        await _appUpdate.CheckAsync();
#else
        await Task.CompletedTask;
#endif
    }

    private async void OnInstallAppUpdateClicked(object? sender, EventArgs e)
    {
#if ANDROID
        await _appUpdate.InstallAsync();
#else
        await Task.CompletedTask;
#endif
    }
}
