namespace MusicSync.AndroidApp.Services.Player;

/// <summary>
/// Niemutowalna kolejka odtwarzania: utwory (tylko te z plikiem na dysku), bieżący utwór, kolejność losowa
/// i tryb powtarzania. Ta sama kolejność losowa trafia do ExoPlayera, więc „następny” z aplikacji,
/// powiadomienia i Android Auto prowadzi do tego samego utworu.
/// </summary>
public sealed class PlaybackQueue
{
    private PlaybackQueue(
        IReadOnlyList<PlayerTrack> tracks,
        int currentIndex,
        bool shuffle,
        IReadOnlyList<int> shuffleOrder,
        PlaybackRepeatMode repeat,
        string? sourcePlaylistId)
    {
        Tracks = tracks;
        CurrentIndex = currentIndex;
        Shuffle = shuffle;
        ShuffleOrder = shuffleOrder;
        Repeat = repeat;
        SourcePlaylistId = sourcePlaylistId;
    }

    public static PlaybackQueue Empty { get; } = new([], -1, false, [], PlaybackRepeatMode.Off, null);

    /// <summary>Utwory w kolejności playlisty.</summary>
    public IReadOnlyList<PlayerTrack> Tracks { get; }

    /// <summary>Indeks bieżącego utworu w <see cref="Tracks"/>; <c>-1</c> dla pustej kolejki.</summary>
    public int CurrentIndex { get; }

    public bool Shuffle { get; }

    /// <summary>Permutacja indeksów <see cref="Tracks"/> używana, gdy <see cref="Shuffle"/> jest włączone.</summary>
    public IReadOnlyList<int> ShuffleOrder { get; }

    public PlaybackRepeatMode Repeat { get; }

    public string? SourcePlaylistId { get; }

    public bool IsEmpty => Tracks.Count == 0;

    public PlayerTrack? CurrentTrack => IsEmpty ? null : Tracks[CurrentIndex];

    /// <summary>Indeksy utworów w kolejności grania.</summary>
    public IReadOnlyList<int> PlayOrder => Shuffle ? ShuffleOrder : Enumerable.Range(0, Tracks.Count).ToArray();

    /// <summary>
    /// Kolejka z playlisty: utwory bez pliku są pomijane, start od <paramref name="startTrackId"/>
    /// albo od pierwszego dostępnego utworu.
    /// </summary>
    public static PlaybackQueue FromPlaylist(
        PlayerPlaylist playlist,
        string? startTrackId = null,
        bool shuffle = false,
        PlaybackRepeatMode repeat = PlaybackRepeatMode.Off,
        Random? random = null)
    {
        ArgumentNullException.ThrowIfNull(playlist);

        var slice = playlist.BuildPlaybackQueue(startTrackId);
        if (slice.Tracks.Count == 0)
        {
            return Empty;
        }

        // Bez startowego utworu przy losowaniu zaczynamy od losowego, jak w innych odtwarzaczach.
        var start = slice.StartIndex;
        if (shuffle && string.IsNullOrWhiteSpace(startTrackId))
        {
            start = (random ?? Random.Shared).Next(slice.Tracks.Count);
        }

        var order = CreateShuffleOrder(slice.Tracks.Count, start, random ?? Random.Shared);
        return new PlaybackQueue(slice.Tracks, start, shuffle, order, repeat, playlist.Id);
    }

    /// <summary>Kolejka z jednego utworu; pusta, gdy utworu brak na dysku.</summary>
    public static PlaybackQueue FromTrack(PlayerTrack track, PlaybackRepeatMode repeat = PlaybackRepeatMode.Off)
    {
        ArgumentNullException.ThrowIfNull(track);
        return track.IsPlayable
            ? new PlaybackQueue([track], 0, false, [0], repeat, null)
            : Empty;
    }

    /// <summary>
    /// Losowa permutacja indeksów, w której bieżący utwór jest pierwszy — włączenie losowania
    /// nie przerywa grającego utworu, a reszta kolejki gra w losowej kolejności.
    /// </summary>
    public static int[] CreateShuffleOrder(int count, int firstIndex, Random random)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentNullException.ThrowIfNull(random);
        if (count == 0)
        {
            return [];
        }

        ArgumentOutOfRangeException.ThrowIfNegative(firstIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(firstIndex, count);

        var rest = Enumerable.Range(0, count).Where(i => i != firstIndex).ToArray();
        for (var i = rest.Length - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (rest[i], rest[j]) = (rest[j], rest[i]);
        }

        return [firstIndex, .. rest];
    }

    public PlaybackQueue WithShuffle(bool enabled, Random? random = null)
    {
        if (IsEmpty)
        {
            return new PlaybackQueue(Tracks, CurrentIndex, enabled, ShuffleOrder, Repeat, SourcePlaylistId);
        }

        // Każde włączenie losuje nową kolejność od bieżącego utworu.
        var order = enabled
            ? CreateShuffleOrder(Tracks.Count, CurrentIndex, random ?? Random.Shared)
            : ShuffleOrder;
        return new PlaybackQueue(Tracks, CurrentIndex, enabled, order, Repeat, SourcePlaylistId);
    }

    public PlaybackQueue WithRepeat(PlaybackRepeatMode repeat) =>
        new(Tracks, CurrentIndex, Shuffle, ShuffleOrder, repeat, SourcePlaylistId);

    public PlaybackQueue WithCurrentIndex(int index)
    {
        if (IsEmpty)
        {
            return this;
        }

        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Tracks.Count);
        return new PlaybackQueue(Tracks, index, Shuffle, ShuffleOrder, Repeat, SourcePlaylistId);
    }

    /// <summary>
    /// Przejmuje stan z odtwarzacza (bieżący utwór, losowanie i powtarzanie mogły się zmienić z powiadomienia
    /// albo Android Auto). Nieprawidłowe wartości (indeks poza kolejką, kolejność niebędąca permutacją)
    /// są ignorowane, a dotychczasowe zostają.
    /// </summary>
    public PlaybackQueue WithPlayerState(int currentIndex, bool shuffle, IReadOnlyList<int>? shuffleOrder, PlaybackRepeatMode repeat)
    {
        if (IsEmpty)
        {
            return this;
        }

        var current = currentIndex >= 0 && currentIndex < Tracks.Count ? currentIndex : CurrentIndex;
        var order = shuffleOrder is not null && IsPermutation(shuffleOrder, Tracks.Count)
            ? shuffleOrder.ToArray()
            : ShuffleOrder;
        var mode = Enum.IsDefined(repeat) ? repeat : Repeat;
        return new PlaybackQueue(Tracks, current, shuffle, order, mode, SourcePlaylistId);
    }

    /// <summary>
    /// Następny utwór. <paramref name="userInitiated"/> = przycisk „następny”; <c>false</c> = koniec utworu.
    /// Powtarzanie utworu dotyczy tylko końca utworu — przycisk przechodzi dalej, ale (jak w ExoPlayerze)
    /// nie zawija kolejki. Zwraca <c>null</c>, gdy nie ma następnego.
    /// </summary>
    public int? GetNextIndex(bool userInitiated)
    {
        if (IsEmpty)
        {
            return null;
        }

        if (Repeat == PlaybackRepeatMode.Track && !userInitiated)
        {
            return CurrentIndex;
        }

        var order = PlayOrder;
        var position = IndexInOrder(order, CurrentIndex);
        if (position + 1 < order.Count)
        {
            return order[position + 1];
        }

        return Repeat == PlaybackRepeatMode.Playlist ? order[0] : null;
    }

    /// <summary>Poprzedni utwór w kolejności grania albo <c>null</c> na początku kolejki (bez powtarzania).</summary>
    public int? GetPreviousIndex()
    {
        if (IsEmpty)
        {
            return null;
        }

        var order = PlayOrder;
        var position = IndexInOrder(order, CurrentIndex);
        if (position > 0)
        {
            return order[position - 1];
        }

        return Repeat == PlaybackRepeatMode.Playlist ? order[^1] : null;
    }

    /// <summary>Zapis kolejki i pozycji do pamięci trwałej.</summary>
    public PlaybackQueueSnapshot ToSnapshot(TimeSpan position) => new(
        PlaybackQueueSnapshot.CurrentVersion,
        SourcePlaylistId,
        Tracks.Select(t => t.TrackId).ToList(),
        CurrentIndex,
        (long)Math.Max(0, position.TotalMilliseconds),
        Shuffle,
        ShuffleOrder.ToList(),
        Repeat);

    /// <summary>
    /// Odtwarza kolejkę z zapisu w bieżącej bibliotece. Utwory usunięte z biblioteki albo bez pliku są pomijane;
    /// gdy zniknął bieżący utwór, startuje następny po nim (od początku). Zwraca <c>null</c>, gdy nic nie zostało.
    /// </summary>
    public static RestoredPlaybackQueue? Restore(PlaybackQueueSnapshot? snapshot, PlayerLibrary library, Random? random = null)
    {
        ArgumentNullException.ThrowIfNull(library);
        if (snapshot?.TrackIds is null || snapshot.TrackIds.Count == 0)
        {
            return null;
        }

        var savedCurrent = Math.Clamp(snapshot.CurrentIndex, 0, snapshot.TrackIds.Count - 1);

        // Stary indeks → nowy indeks (tylko utwory, które nadal da się zagrać).
        var tracks = new List<PlayerTrack>();
        var newIndexByOld = new Dictionary<int, int>();
        for (var i = 0; i < snapshot.TrackIds.Count; i++)
        {
            var track = library.FindTrack(snapshot.TrackIds[i]);
            if (track is { IsPlayable: true })
            {
                newIndexByOld[i] = tracks.Count;
                tracks.Add(track);
            }
        }

        if (tracks.Count == 0)
        {
            return null;
        }

        var position = TimeSpan.FromMilliseconds(Math.Max(0, snapshot.PositionMs));
        int current;
        if (newIndexByOld.TryGetValue(savedCurrent, out var kept))
        {
            current = kept;
            var duration = tracks[current].Duration;
            if (duration is { } d && position >= d)
            {
                position = TimeSpan.Zero;
            }
        }
        else
        {
            // Bieżący utwór zniknął: pierwszy zachowany po nim, a gdy takiego nie ma — ostatni przed nim.
            var after = newIndexByOld.Where(p => p.Key > savedCurrent).Select(p => (int?)p.Value).FirstOrDefault();
            current = after ?? newIndexByOld.Where(p => p.Key < savedCurrent).Select(p => p.Value).Last();
            position = TimeSpan.Zero;
        }

        var order = RemapShuffleOrder(snapshot.ShuffleOrder, snapshot.TrackIds.Count, newIndexByOld)
                    ?? CreateShuffleOrder(tracks.Count, current, random ?? Random.Shared);

        var repeat = Enum.IsDefined(snapshot.Repeat) ? snapshot.Repeat : PlaybackRepeatMode.Off;
        var queue = new PlaybackQueue(tracks, current, snapshot.Shuffle, order, repeat, snapshot.SourcePlaylistId);
        return new RestoredPlaybackQueue(queue, position);
    }

    /// <summary>
    /// Przenosi zapisaną kolejność losową na nowe indeksy. <c>null</c>, gdy zapis nie jest poprawną permutacją.
    /// </summary>
    private static int[]? RemapShuffleOrder(IReadOnlyList<int>? savedOrder, int savedCount, Dictionary<int, int> newIndexByOld)
    {
        if (savedOrder is null || savedOrder.Count != savedCount)
        {
            return null;
        }

        var seen = new HashSet<int>();
        var result = new List<int>(newIndexByOld.Count);
        foreach (var oldIndex in savedOrder)
        {
            if (oldIndex < 0 || oldIndex >= savedCount || !seen.Add(oldIndex))
            {
                return null;
            }

            if (newIndexByOld.TryGetValue(oldIndex, out var newIndex))
            {
                result.Add(newIndex);
            }
        }

        return result.ToArray();
    }

    private static bool IsPermutation(IReadOnlyList<int> order, int count)
    {
        if (order.Count != count)
        {
            return false;
        }

        var seen = new bool[count];
        foreach (var index in order)
        {
            if (index < 0 || index >= count || seen[index])
            {
                return false;
            }

            seen[index] = true;
        }

        return true;
    }

    private static int IndexInOrder(IReadOnlyList<int> order, int index)
    {
        for (var i = 0; i < order.Count; i++)
        {
            if (order[i] == index)
            {
                return i;
            }
        }

        return 0;
    }
}

/// <summary>Kolejka odtworzona z zapisu wraz z pozycją, od której wznowić.</summary>
public sealed record RestoredPlaybackQueue(PlaybackQueue Queue, TimeSpan Position);

/// <summary>
/// Zapis kolejki i pozycji (<c>playback-queue.json</c>) — wznowienie po ponownym uruchomieniu aplikacji.
/// </summary>
public sealed record PlaybackQueueSnapshot(
    int Version,
    string? SourcePlaylistId,
    List<string> TrackIds,
    int CurrentIndex,
    long PositionMs,
    bool Shuffle,
    List<int>? ShuffleOrder,
    PlaybackRepeatMode Repeat)
{
    public const int CurrentVersion = 1;
}
