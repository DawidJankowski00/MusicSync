using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Views;

/// <summary>
/// Zakładka startowa „Odtwarzacz”: powitanie, kafelki, „Ostatnio odtwarzane”, „Twoje playlisty”
/// i lista utworów. Biblioteka i historia odświeżają się przy każdym pokazaniu zakładki,
/// więc zmiany po aktualizacji playlist są widoczne bez restartu.
/// </summary>
public partial class PlayerPage : ContentPage
{
    private readonly PlayerHomeViewModel _viewModel;
    private readonly MusicSync.AndroidApp.Playback.MediaPermissionPrompt _mediaPermission;
    private Window? _resumeWindow;

    public PlayerPage(PlayerHomeViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;
        // MS-51: bez zgody odtwarzacz widzi tylko pliki tej instalacji; pasek prosi o zgodę i pozwala ponowić.
        _mediaPermission = new MusicSync.AndroidApp.Playback.MediaPermissionPrompt(
            new MusicSync.AndroidApp.Playback.AndroidMediaPermission(Android.App.Application.Context),
            new MusicSync.AndroidApp.Playback.PreferencesMediaPermissionPromptStore());
        MediaPermissionBanner.BindingContext = _mediaPermission;
        MiniPlayerView.AttachTo(this);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        // Powrót z ustawień aplikacji nie wywołuje OnAppearing, więc zgodę sprawdzamy też po wznowieniu okna.
        _resumeWindow = Window;
        if (_resumeWindow is not null)
        {
            _resumeWindow.Resumed += OnWindowResumed;
        }

        await _mediaPermission.OnAppearingAsync();
        await _viewModel.RefreshAsync();
    }

    protected override void OnDisappearing()
    {
        if (_resumeWindow is not null)
        {
            _resumeWindow.Resumed -= OnWindowResumed;
            _resumeWindow = null;
        }

        base.OnDisappearing();
    }

    private async void OnWindowResumed(object? sender, EventArgs e)
    {
        var wasVisible = _mediaPermission.IsVisible;
        if (await _mediaPermission.OnAppearingAsync() && wasVisible)
        {
            await _viewModel.RefreshAsync();
        }
    }

    private async void OnMediaPermissionRetryClicked(object? sender, EventArgs e)
    {
        if (await _mediaPermission.RetryAsync())
        {
            await _viewModel.RefreshAsync();
        }
    }

    private async void OnAddPlaylistClicked(object? sender, EventArgs e)
    {
        if (Shell.Current is not null)
        {
            await Shell.Current.GoToAsync("//MainPage");
        }
    }

    private async void OnSearchClicked(object? sender, EventArgs e) => await _viewModel.OpenSearchAsync();

    private void OnPlaylistsFilterClicked(object? sender, EventArgs e) => _viewModel.SetFilter(PlayerHomeFilter.Playlists);

    private void OnTracksFilterClicked(object? sender, EventArgs e) => _viewModel.SetFilter(PlayerHomeFilter.Tracks);

    private async void OnTileTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is PlayerPlaylistItem item)
        {
            await _viewModel.PlayTileAsync(item);
        }
    }

    private async void OnRecentTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is PlayerRecentItem item)
        {
            await _viewModel.PlayRecentAsync(item);
        }
    }

    private async void OnPlaylistRowTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is PlayerPlaylistItem item)
        {
            await _viewModel.OpenPlaylistAsync(item);
        }
    }

    private async void OnTrackTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is PlayerTrackItem item)
        {
            await _viewModel.PlayTrackItemAsync(item);
        }
    }
}
