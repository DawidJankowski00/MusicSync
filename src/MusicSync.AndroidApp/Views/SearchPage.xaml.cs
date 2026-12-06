using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Views;

/// <summary>Wyszukiwarka biblioteki: wyniki na żywo; utwór gra od razu, playlista otwiera swój widok.</summary>
public partial class SearchPage : ContentPage
{
    private readonly SearchViewModel _viewModel;

    public SearchPage(SearchViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;
        MiniPlayerView.AttachTo(this);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
        QueryEntry.Focus();
    }

    private async void OnTrackTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is PlayerTrackItem item)
        {
            await _viewModel.PlayTrackAsync(item);
        }
    }

    private async void OnPlaylistTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is PlayerPlaylistItem item)
        {
            await _viewModel.OpenPlaylistAsync(item);
        }
    }
}
