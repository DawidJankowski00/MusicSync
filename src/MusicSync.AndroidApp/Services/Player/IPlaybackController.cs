namespace MusicSync.AndroidApp.Services.Player;

/// <summary>
/// Tryb powtarzania odtwarzacza.
/// </summary>
public enum PlaybackRepeatMode
{
    /// <summary>Po ostatnim utworze kolejki odtwarzanie się kończy.</summary>
    Off,

    /// <summary>Po ostatnim utworze kolejka zaczyna się od początku.</summary>
    Playlist,

    /// <summary>Bieżący utwór gra w kółko (przycisk „następny” nadal przechodzi dalej).</summary>
    Track
}

/// <summary>
/// Migawka stanu odtwarzacza dla widoków: bieżący utwór, pozycja, kolejka i tryby.
/// </summary>
/// <param name="Queue">Utwory kolejki w kolejności playlisty (nie w kolejności losowej).</param>
/// <param name="CurrentIndex">Indeks bieżącego utworu w <paramref name="Queue"/> albo <c>-1</c>, gdy kolejka jest pusta.</param>
/// <param name="PlayOrder">Indeksy z <paramref name="Queue"/> w kolejności grania (przy losowaniu inna niż playlisty).</param>
/// <param name="SourcePlaylistId">Playlista, z której zbudowano kolejkę, albo <c>null</c> dla pojedynczego utworu.</param>
public sealed record PlaybackStatus(
    IReadOnlyList<PlayerTrack> Queue,
    int CurrentIndex,
    IReadOnlyList<int> PlayOrder,
    TimeSpan Position,
    TimeSpan? Duration,
    bool IsPlaying,
    bool IsBuffering,
    bool Shuffle,
    PlaybackRepeatMode Repeat,
    string? SourcePlaylistId,
    string? ErrorMessage = null)
{
    public static PlaybackStatus Empty { get; } = new(
        [], -1, [], TimeSpan.Zero, null, false, false, false, PlaybackRepeatMode.Off, null);

    public PlayerTrack? CurrentTrack =>
        CurrentIndex >= 0 && CurrentIndex < Queue.Count ? Queue[CurrentIndex] : null;

    public bool HasQueue => Queue.Count > 0;
}

/// <summary>
/// Sterowanie odtwarzaczem z widoków aplikacji. Ten sam odtwarzacz obsługuje też powiadomienie,
/// ekran blokady, przyciski słuchawek i Android Auto (przez sesję multimedialną).
/// </summary>
public interface IPlaybackController
{
    /// <summary>Bieżący stan; po każdej zmianie zgłaszany też przez <see cref="StatusChanged"/>.</summary>
    PlaybackStatus Status { get; }

    /// <summary>Zmiana stanu (utwór, odtwarzanie, kolejka, tryby, a w trakcie grania także pozycja co sekundę).</summary>
    event EventHandler<PlaybackStatus>? StatusChanged;

    /// <summary>
    /// Gra playlistę od wskazanego utworu (albo od pierwszego, gdy <paramref name="startTrackId"/> jest pusty
    /// lub utworu brak na dysku). Utwory bez pliku są pomijane.
    /// </summary>
    Task PlayPlaylistAsync(PlayerPlaylist playlist, string? startTrackId = null, CancellationToken cancellationToken = default);

    /// <summary>Gra pojedynczy utwór (kolejka z jednego utworu).</summary>
    Task PlayTrackAsync(PlayerTrack track, CancellationToken cancellationToken = default);

    Task PauseAsync();

    Task ResumeAsync();

    Task TogglePlayPauseAsync();

    Task NextAsync();

    /// <summary>Poprzedni utwór, a po pierwszych sekundach utworu — powrót na jego początek.</summary>
    Task PreviousAsync();

    Task SeekAsync(TimeSpan position);

    /// <summary>Przejście do utworu z kolejki (indeks w kolejności playlisty).</summary>
    Task SkipToQueueItemAsync(int queueIndex);

    Task SetShuffleAsync(bool enabled);

    Task SetRepeatAsync(PlaybackRepeatMode mode);

    /// <summary>
    /// Odtwarza zapamiętaną kolejkę i pozycję po ponownym uruchomieniu aplikacji — bez włączania dźwięku.
    /// </summary>
    Task RestoreAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Reguły przycisku odtwórz/pauza, wspólne z interfejsem Media3 (<c>Util.shouldShowPlayButton</c>).
/// </summary>
public static class PlaybackToggle
{
    /// <summary>
    /// <c>true</c>, gdy przełącznik ma wznowić odtwarzanie, a <c>false</c>, gdy ma je wstrzymać.
    /// Buforowanie z zamiarem grania (<paramref name="playWhenReady"/>) to „gra”, więc przycisk wstrzymuje.
    /// Koniec kolejki, błąd (stan bezczynny) i wstrzymanie przez system (np. chwilowa utrata fokusu audio) to „nie gra”.
    /// </summary>
    public static bool ShouldResume(bool playWhenReady, bool idleOrEnded, bool suppressed) =>
        !playWhenReady || idleOrEnded || suppressed;
}
