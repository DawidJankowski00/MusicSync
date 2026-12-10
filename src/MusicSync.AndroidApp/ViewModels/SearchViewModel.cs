using System.Collections.ObjectModel;
using MusicSync.AndroidApp.Services.Player;

using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;

namespace MusicSync.AndroidApp.ViewModels;

/// <summary>
/// View-model wyszukiwarki: wyniki na żywo (playlisty i utwory) z biblioteki odtwarzacza.
/// Dotknięcie utworu gra go, dotknięcie playlisty otwiera jej widok.
/// </summary>
public sealed class SearchViewModel : PlayerObservable
{
    private readonly IPlayerLibraryProvider _libraryProvider;
    private readonly IPlaybackController _controller;
    private readonly IPlayerNavigator _navigator;
    private readonly PlayerCovers _covers;
    private readonly Action<Action> _dispatch;

    private PlayerLibrary? _library;
    private string _query = string.Empty;
    private string _statusMessage = string.Empty;

    public SearchViewModel(
        IPlayerLibraryProvider libraryProvider,
        IPlaybackController controller,
        IPlayerNavigator navigator,
        PlayerCovers covers,
        Action<Action>? dispatch = null)
    {
        _libraryProvider = libraryProvider ?? throw new ArgumentNullException(nameof(libraryProvider));
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _navigator = navigator ?? throw new ArgumentNullException(nameof(navigator));
        _covers = covers ?? throw new ArgumentNullException(nameof(covers));
        _dispatch = dispatch ?? (action => action());
    }

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value ?? string.Empty))
            {
                Recompute();
            }
        }
    }

    public ObservableCollection<PlayerPlaylistItem> Playlists { get; } = [];

    public ObservableCollection<PlayerTrackItem> Tracks { get; } = [];

    public bool HasQuery => !string.IsNullOrWhiteSpace(_query);

    public bool HasResults => Playlists.Count > 0 || Tracks.Count > 0;

    public bool HasPlaylists => Playlists.Count > 0;

    public bool HasTracks => Tracks.Count > 0;

    /// <summary>„Brak wyników” — tylko gdy zapytanie coś wpisano, a nic nie pasuje.</summary>
    public bool ShowNoResults => HasQuery && !HasResults;

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                Raise(nameof(HasStatusMessage));
            }
        }
    }

    public bool HasStatusMessage => _statusMessage.Length > 0;

    /// <summary>Wczytuje bibliotekę i odświeża wyniki dla bieżącego zapytania.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var library = await _libraryProvider.LoadAsync(cancellationToken).ConfigureAwait(false);
            // Wczytanie kończy się na wątku puli; kolekcje związane z widokiem zmieniamy w wątku UI.
            _dispatch(() =>
            {
                _library = library;
                Recompute();
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _dispatch(() => StatusMessage = Text.Format(Player.LibraryLoadFailed, ex.Message));
        }
    }

    public async Task PlayTrackAsync(PlayerTrackItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        await _controller.PlayTrackAsync(item.Track).ConfigureAwait(false);
    }

    public Task OpenPlaylistAsync(PlayerPlaylistItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _navigator.OpenPlaylistAsync(item.Playlist.Id);
    }

    private void Recompute()
    {
        Playlists.Clear();
        Tracks.Clear();

        if (_library is not null && HasQuery)
        {
            var result = LibrarySearch.Search(_library, _query, includeMissingTracks: false);
            foreach (var playlist in result.Playlists)
            {
                Playlists.Add(new PlayerPlaylistItem(playlist, _covers.ForPlaylist(playlist)));
            }

            foreach (var track in result.Tracks)
            {
                Tracks.Add(new PlayerTrackItem(track, _covers.ForTrack(track)));
            }
        }

        Raise(nameof(HasQuery));
        Raise(nameof(HasResults));
        Raise(nameof(HasPlaylists));
        Raise(nameof(HasTracks));
        Raise(nameof(ShowNoResults));
    }
}
