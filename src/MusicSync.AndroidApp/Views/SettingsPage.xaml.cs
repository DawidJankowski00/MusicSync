using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Views;

public partial class SettingsPage : ContentPage
{
    private readonly SettingsViewModel _viewModel;

    public SettingsPage()
    {
        InitializeComponent();
        _viewModel = new SettingsViewModel(
            new MauiSettingsStore(),
            new SyncApiClient(SettingsHttpClients.CreateForHealth()),
            new SyncApiClient(SettingsHttpClients.CreateForToolsUpdate()));
        BindingContext = _viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }

    private async void OnSaveClicked(object? sender, EventArgs e) =>
        await _viewModel.SaveAsync();

    private async void OnTestConnectionClicked(object? sender, EventArgs e) =>
        await _viewModel.TestConnectionAsync();

    private async void OnUpdateToolsClicked(object? sender, EventArgs e) =>
        await _viewModel.UpdateToolsAsync();
}
