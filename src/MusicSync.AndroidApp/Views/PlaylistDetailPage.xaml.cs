using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Views;

/// <summary>Widok playlisty: okładka, nazwa, liczba i czas utworów, Odtwarzaj / Losowo i lista utworów.</summary>
[QueryProperty(nameof(PlaylistId), "id")]
public partial class PlaylistDetailPage : ContentPage
{
    private readonly PlaylistDetailViewModel _viewModel;
    private string? _playlistId;

    public PlaylistDetailPage(PlaylistDetailViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;
        MiniPlayerView.AttachTo(this);
    }

    public string? PlaylistId
    {
        get => _playlistId;
        set => _playlistId = value; // Shell sam dekoduje parametr; drugie dekodowanie psułoby identyfikatory ze znakiem %.
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync(_playlistId);
        _viewModel.Attach();
    }

    protected override void OnDisappearing()
    {
        _viewModel.Detach();
        base.OnDisappearing();
    }

    private async void OnPlayClicked(object? sender, EventArgs e) => await _viewModel.PlayAsync();

    private async void OnShuffleClicked(object? sender, EventArgs e) => await _viewModel.ShuffleAsync();

    private async void OnTrackTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is PlayerTrackItem item)
        {
            await _viewModel.PlayTrackAsync(item);
        }
    }
}
