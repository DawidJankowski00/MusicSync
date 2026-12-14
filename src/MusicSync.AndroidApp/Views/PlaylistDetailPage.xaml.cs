using MusicSync.AndroidApp.Resources.Strings;
using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Services.Player;
using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Views;

/// <summary>Widok playlisty: okładka, nazwa, liczba i czas utworów, Odtwarzaj / Losowo i lista utworów.</summary>
[QueryProperty(nameof(PlaylistId), "id")]
public partial class PlaylistDetailPage : ContentPage
{
    private readonly PlaylistDetailViewModel _viewModel;
    private readonly PlaylistUpdateService _playlistUpdates;
    private readonly IPlaybackController _player;
    private readonly ToolbarItem _deleteItem;
    private string? _playlistId;

    public PlaylistDetailPage(PlaylistDetailViewModel viewModel, PlaylistUpdateService playlistUpdates, IPlaybackController player)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _playlistUpdates = playlistUpdates;
        _player = player;
        BindingContext = _viewModel;
        MiniPlayerView.AttachTo(this);
        _deleteItem = new ToolbarItem
        {
            Text = Sync.PlaylistDeleteAction,
            Order = ToolbarItemOrder.Primary
        };
        SemanticProperties.SetHint(_deleteItem, Sync.PlaylistDeleteActionHint);
        _deleteItem.Clicked += OnDeleteClicked;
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
        // "All tracks" is not a synced playlist and cannot be deleted.
        if (_viewModel.CanDelete && !ToolbarItems.Contains(_deleteItem))
        {
            ToolbarItems.Add(_deleteItem);
        }
        else if (!_viewModel.CanDelete)
        {
            ToolbarItems.Remove(_deleteItem);
        }
    }

    private async void OnDeleteClicked(object? sender, EventArgs e)
    {
        if (_viewModel.PlaylistUrl is not { } url)
        {
            return;
        }

        var result = await PlaylistDeleteDialog.RunAsync(this, _playlistUpdates, _player, url);
        if (result is null)
        {
            return;
        }

        await DisplayAlertAsync(Sync.PlaylistDeleteAction, PlaylistDeletion.Describe(result), Sync.PlaylistDeleteClose);
        if (result.Outcome is PlaylistDeletionOutcome.Deleted or PlaylistDeletionOutcome.NotFound)
        {
            await Shell.Current.GoToAsync("..");
        }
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
