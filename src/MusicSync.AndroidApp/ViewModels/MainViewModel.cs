using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using MusicSync.AndroidApp.Services;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.ViewModels;

/// <summary>Dostęp do platformy potrzebny ekranowi głównemu (na Androidzie: MAUI; w testach: atrapy).</summary>
public interface IMainPlatform
{
    /// <summary>Tekst ze schowka albo null.</summary>
    Task<string?> ReadClipboardAsync();

    /// <summary>Włącza/wyłącza gaszenie ekranu (MVP: ekran nie gaśnie w trakcie transferu).</summary>
    void SetKeepScreenOn(bool keepOn);

    /// <summary>Uruchamia akcję w wątku UI (zmiany listy zadań przychodzą z wątku tła).</summary>
    void RunOnUiThread(Action action);
}

/// <summary>
/// View-model ekranu głównego: link (z „Udostępnij” albo schowka), wybór silnika (Spotify Direct tylko,
/// gdy serwer zgłasza go jako dostępny), opcjonalny folder, lista zadań z postępem i ostatnią linią logu.
/// Odpytywanie, pobieranie i zapis wykonuje <see cref="SyncOrchestrator"/>; bez referencji do MAUI.
/// </summary>
public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly ISettingsStore _settings;
    private readonly ISyncApiClient _client;
    private readonly SyncOrchestrator _orchestrator;
    private readonly IShareLinkInbox _inbox;
    private readonly IMainPlatform _platform;
    private readonly PlaylistUpdateService? _playlistUpdates;

    private string _url = string.Empty;
    private string _folderName = string.Empty;
    private bool _useSpotifyDirect;
    private bool _isSpotifyDirectAvailable;
    private bool _isConfigured;
    private bool _isBusy;
    private string _statusMessage = string.Empty;
    private bool _keepScreenOn;

    public MainViewModel(
        ISettingsStore settings,
        ISyncApiClient client,
        SyncOrchestrator orchestrator,
        IShareLinkInbox inbox,
        IMainPlatform platform,
        PlaylistUpdateService? playlistUpdates = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
        _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _playlistUpdates = playlistUpdates;

        _inbox.LinkReceived += OnLinkReceived;
        _orchestrator.Changed += (_, _) => _platform.RunOnUiThread(RefreshJobs);
        if (_playlistUpdates is not null)
        {
            _playlistUpdates.Changed += (_, _) => _platform.RunOnUiThread(RefreshPlaylists);
        }

        RefreshJobs();
        RefreshPlaylists();
    }

    public ObservableCollection<MainJobItem> Jobs { get; } = [];

    /// <summary>Zsynchronizowane (żywe) playlisty z indeksu biblioteki.</summary>
    public ObservableCollection<MainPlaylistItem> Playlists { get; } = [];

    /// <summary>Ostatni komunikat aktualizacji playlist (postęp albo podsumowanie).</summary>
    public string PlaylistStatus { get; private set; } = string.Empty;

    /// <summary>Informacja o utworach, których nie ma już na żadnej playliście (zostają w All — Q4).</summary>
    public string UnassignedTracksText { get; private set; } = string.Empty;

    public bool IsUpdatingPlaylists { get; private set; }

    public bool CanUpdatePlaylists => _playlistUpdates is not null && IsConfigured && !IsUpdatingPlaylists;

    /// <summary>Praca aktualizacji playlist uruchomiona w tle z ekranu (do oczekiwania w testach).</summary>
    public Task PlaylistWork { get; private set; } = Task.CompletedTask;

    public string Url
    {
        get => _url;
        set => SetProperty(ref _url, value ?? string.Empty);
    }

    public string FolderName
    {
        get => _folderName;
        set => SetProperty(ref _folderName, value ?? string.Empty);
    }

    /// <summary>Silnik 2 zamiast domyślnego spotDL; nie da się go włączyć, gdy serwer go nie oferuje.</summary>
    public bool UseSpotifyDirect
    {
        get => _useSpotifyDirect;
        set => SetProperty(ref _useSpotifyDirect, value && _isSpotifyDirectAvailable);
    }

    public bool IsSpotifyDirectAvailable
    {
        get => _isSpotifyDirectAvailable;
        private set
        {
            if (SetProperty(ref _isSpotifyDirectAvailable, value) && !value)
            {
                UseSpotifyDirect = false;
            }
        }
    }

    /// <summary>Czy w ustawieniach jest adres serwera i klucz.</summary>
    public bool IsConfigured
    {
        get => _isConfigured;
        private set
        {
            if (SetProperty(ref _isConfigured, value))
            {
                OnPropertyChanged(nameof(CanSubmit));
                OnPropertyChanged(nameof(CanUpdatePlaylists));
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanSubmit));
            }
        }
    }

    public bool CanSubmit => IsConfigured && !IsBusy;

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Wywoływane przy każdym pokazaniu ekranu: wczytuje ustawienia (mogły się zmienić na ekranie
    /// ustawień), sprawdza dostępne silniki i przejmuje link z „Udostępnij”, jeśli czeka.
    /// </summary>
    public async Task OnAppearingAsync(CancellationToken cancellationToken = default)
    {
        if (_inbox.ConsumePendingUrl() is { } pending)
        {
            Url = pending;
        }

        if (_playlistUpdates is { NeedsMigration: true, IsRunning: false })
        {
            // Pierwsze pokazanie ekranu po starcie: stare foldery playlist idą do All (bez PC, więc i bez ustawień).
            // W tle — lista i status odświeżą się przez zdarzenie Changed.
            StartPlaylistWork(token => _playlistUpdates.MigrateLegacyFoldersAsync(token));
        }
        else if (_playlistUpdates is { IsRunning: false })
        {
            // Lista playlist jest lokalna (indeks biblioteki), więc pokazujemy ją także bez połączenia z PC.
            await _playlistUpdates.LoadAsync(cancellationToken);
        }

        SettingsValues values;
        try
        {
            values = await _settings.LoadAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            IsConfigured = false;
            StatusMessage = $"Nie udało się wczytać ustawień: {ex.Message}";
            return;
        }

        if (!SettingsUrlValidator.TryNormalizeServerUrl(values.ServerUrl, out var serverUrl, out _) ||
            string.IsNullOrWhiteSpace(values.ApiKey))
        {
            IsConfigured = false;
            IsSpotifyDirectAvailable = false;
            StatusMessage = "Najpierw ustaw adres serwera PC i klucz w zakładce Ustawienia.";
            return;
        }

        _client.Configure(serverUrl, values.ApiKey);
        IsConfigured = true;
        if (_orchestrator.HasActiveJobs)
        {
            // Zadania w toku (np. po zmianie adresu w Ustawieniach) - pętla wznawia odpytywanie.
            _ = _orchestrator.EnsurePolling();
        }

        try
        {
            var health = await _client.GetHealthAsync(cancellationToken);
            IsSpotifyDirectAvailable = health.SpotifyDirectAvailable;
            StatusMessage = health.SpotDlAvailable || health.SpotifyDirectAvailable
                ? string.Empty
                : "Serwer PC działa, ale żaden silnik nie jest gotowy (sprawdź spotDL na PC).";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Bez health nie wiemy, czy Spotify Direct działa - zostaje domyślny spotDL; zlecić można i tak.
            IsSpotifyDirectAvailable = false;
            StatusMessage = $"Nie udało się połączyć z serwerem PC: {ex.Message}";
        }
    }

    /// <summary>Wkleja link Spotify ze schowka (tekst może zawierać więcej niż sam link).</summary>
    public async Task PasteFromClipboardAsync()
    {
        string? text;
        try
        {
            text = await _platform.ReadClipboardAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Nie udało się odczytać schowka: {ex.Message}";
            return;
        }

        if (ShareLinkParser.TryExtractSpotifyUrl(text, out var url))
        {
            Url = url;
            StatusMessage = string.Empty;
        }
        else
        {
            StatusMessage = "W schowku nie ma linku Spotify (open.spotify.com).";
        }
    }

    /// <summary>Zleca zadanie na PC i uruchamia odpytywanie oraz automatyczne pobieranie.</summary>
    public async Task SubmitAsync(CancellationToken cancellationToken = default)
    {
        if (!CanSubmit)
        {
            if (!IsConfigured)
            {
                StatusMessage = "Najpierw ustaw adres serwera PC i klucz w zakładce Ustawienia.";
            }

            return;
        }

        if (!ShareLinkParser.TryExtractSpotifyUrl(Url, out var url))
        {
            StatusMessage = "Podaj link Spotify do playlisty, albumu lub utworu (open.spotify.com).";
            return;
        }

        if (_playlistUpdates is not null && PlaylistUpdateService.IsPlaylistUrl(url))
        {
            // Playlista staje się żywą playlistą: utwory raz w Music/MusicSync/All, skład w pliku .m3u8
            // nazwanym jak playlista (dawny folder playlisty). Odczyt składu na PC trwa minuty, więc w tle.
            var playlistUrl = url;
            Url = string.Empty;
            StatusMessage = string.IsNullOrWhiteSpace(FolderName)
                ? "Dodaję playlistę do aktualizowanych. Utwory trafią do Music/MusicSync/All, playlista do pliku .m3u8."
                : "Dodaję playlistę do aktualizowanych (nazwa pliku .m3u8 jak w Spotify; folder dotyczy tylko albumów i utworów).";
            StartPlaylistWork(token => _playlistUpdates.AddPlaylistAsync(playlistUrl, token));
            return;
        }

        var engine = UseSpotifyDirect && IsSpotifyDirectAvailable ? DownloadEngine.SpotifyDirect : DownloadEngine.SpotDl;
        IsBusy = true;
        try
        {
            await _orchestrator.StartJobAsync(url, engine, FolderName, cancellationToken);
            _ = _orchestrator.EnsurePolling();
            Url = string.Empty;
            StatusMessage = "Zlecono zadanie. Pliki trafią do Music/MusicSync, gdy serwer PC skończy.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusMessage = $"Nie udało się zlecić zadania: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }

        RefreshJobs();
    }

    /// <summary>
    /// Przycisk „Aktualizuj playlisty”: dla każdej playlisty z indeksu pobiera nowe utwory i odświeża .m3u8.
    /// Praca idzie w tle (z powiadomieniem ForegroundService); zwrócone zadanie kończy się razem z nią.
    /// </summary>
    public Task UpdatePlaylistsAsync()
    {
        if (_playlistUpdates is null)
        {
            return Task.CompletedTask;
        }

        if (!IsConfigured)
        {
            SetPlaylistStatus("Najpierw ustaw adres serwera PC i klucz w zakładce Ustawienia.");
            return Task.CompletedTask;
        }

        if (IsUpdatingPlaylists)
        {
            return PlaylistWork;
        }

        StartPlaylistWork(token => _playlistUpdates.UpdateAllAsync(token));
        return PlaylistWork;
    }

    private void StartPlaylistWork(Func<CancellationToken, Task> work)
    {
        PlaylistWork = RunPlaylistWorkAsync(work);
        RefreshPlaylists();
    }

    private async Task RunPlaylistWorkAsync(Func<CancellationToken, Task> work)
    {
        try
        {
            await work(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _platform.RunOnUiThread(() => SetPlaylistStatus($"Aktualizacja playlist nie powiodła się: {ex.Message}"));
        }
    }

    private void RefreshPlaylists()
    {
        if (_playlistUpdates is null)
        {
            return;
        }

        var entries = _playlistUpdates.Playlists;
        var results = _playlistUpdates.LastResults;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var result = results.FirstOrDefault(r => string.Equals(r.Url, entry.Url, StringComparison.Ordinal));
            var existing = Playlists.FirstOrDefault(item => string.Equals(item.Url, entry.Url, StringComparison.Ordinal));
            if (existing is null)
            {
                Playlists.Insert(i, new MainPlaylistItem(entry, result));
            }
            else
            {
                existing.Update(entry, result);
                var index = Playlists.IndexOf(existing);
                if (index != i)
                {
                    Playlists.Move(index, i);
                }
            }
        }

        while (Playlists.Count > entries.Count)
        {
            Playlists.RemoveAt(Playlists.Count - 1);
        }

        var unassigned = _playlistUpdates.UnassignedTrackCount;
        var unassignedText = unassigned > 0
            ? $"Utwory spoza playlist: {unassigned} (zostają w Music/MusicSync/All)."
            : string.Empty;
        if (unassignedText != UnassignedTracksText)
        {
            UnassignedTracksText = unassignedText;
            OnPropertyChanged(nameof(UnassignedTracksText));
        }

        SetPlaylistStatus(_playlistUpdates.StatusMessage);
        var running = _playlistUpdates.IsRunning;
        if (running != IsUpdatingPlaylists)
        {
            IsUpdatingPlaylists = running;
            OnPropertyChanged(nameof(IsUpdatingPlaylists));
            OnPropertyChanged(nameof(CanUpdatePlaylists));
        }

        UpdateKeepScreenOn();
    }

    private void SetPlaylistStatus(string message)
    {
        if (message != PlaylistStatus)
        {
            PlaylistStatus = message;
            OnPropertyChanged(nameof(PlaylistStatus));
        }
    }

    private void OnLinkReceived(object? sender, string url) =>
        _platform.RunOnUiThread(() =>
        {
            // Link z „Udostępnij” przy działającej aplikacji: wypełniamy pole i zdejmujemy go ze skrzynki.
            _inbox.ConsumePendingUrl();
            Url = url;
        });

    private void RefreshJobs()
    {
        var snapshots = _orchestrator.Jobs;
        for (var i = 0; i < snapshots.Count; i++)
        {
            var snapshot = snapshots[i];
            var existing = Jobs.FirstOrDefault(item => item.JobId == snapshot.JobId);
            if (existing is null)
            {
                Jobs.Insert(i, new MainJobItem(snapshot));
            }
            else
            {
                existing.Update(snapshot);
                var index = Jobs.IndexOf(existing);
                if (index != i)
                {
                    Jobs.Move(index, i);
                }
            }
        }

        UpdateKeepScreenOn();
    }

    private void UpdateKeepScreenOn()
    {
        var keepOn = _orchestrator.HasActiveJobs || _playlistUpdates is { IsRunning: true };
        if (keepOn != _keepScreenOn)
        {
            _keepScreenOn = keepOn;
            _platform.SetKeepScreenOn(keepOn);
        }
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>Wiersz listy zadań na ekranie głównym.</summary>
public sealed class MainJobItem : INotifyPropertyChanged
{
    private SyncJobSnapshot _snapshot;

    public MainJobItem(SyncJobSnapshot snapshot)
    {
        _snapshot = snapshot;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Guid JobId => _snapshot.JobId;

    public string Title => _snapshot.FolderName ?? _snapshot.Url;

    public string Subtitle => $"{(_snapshot.Engine == DownloadEngine.SpotifyDirect ? "Spotify Direct" : "spotDL")} · {PhaseText}";

    public string PhaseText => _snapshot.Phase switch
    {
        SyncJobPhase.Processing when _snapshot.TotalFiles > 0 => $"PC pobiera {_snapshot.ReadyFiles}/{_snapshot.TotalFiles}",
        SyncJobPhase.Processing => "PC pobiera",
        SyncJobPhase.Transferring => $"Przesyłanie na telefon {_snapshot.SavedFiles + _snapshot.SkippedFiles + _snapshot.FailedFiles}/{_snapshot.TotalFiles}",
        SyncJobPhase.Completed => "Gotowe",
        _ => "Zakończone z problemami"
    };

    public double Progress => _snapshot.Progress;

    public string LastMessage => _snapshot.LastMessage;

    public bool IsActive => _snapshot.IsActive;

    public void Update(SyncJobSnapshot snapshot)
    {
        if (snapshot == _snapshot)
        {
            return;
        }

        _snapshot = snapshot;
        foreach (var name in new[] { nameof(Title), nameof(Subtitle), nameof(PhaseText), nameof(Progress), nameof(LastMessage), nameof(IsActive) })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
