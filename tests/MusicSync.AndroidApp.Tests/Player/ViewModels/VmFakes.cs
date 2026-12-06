using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Services.Player;

namespace MusicSync.AndroidApp.Tests.Player.ViewModels;

internal sealed class AllExistResolver : ITrackFileResolver
{
    public ResolvedTrackFile Resolve(LibraryTrackEntry track) =>
        new(track.FileName == "missing.mp3" ? string.Empty : "/music/" + track.FileName, track.FileName != "missing.mp3");
}

internal static class VmFixtures
{
    public const string P1 = "https://open.spotify.com/playlist/P1";
    public const string P2 = "https://open.spotify.com/playlist/P2";

    /// <summary>Biblioteka: 4 odtwarzalne utwory, 1 bez pliku, playlisty „Rock” (P1) i „Pop” (P2).</summary>
    public static PlayerLibrary Library(int extraPlaylists = 0)
    {
        var index = new LibraryIndex();
        index.UpsertTrack(new LibraryTrackEntry("t1", "call.mp3", "Call Me Maybe", ["Carly"], null, 200));
        index.UpsertTrack(new LibraryTrackEntry("t2", "b.mp3", "Bohemian", ["Queen"], null, 355));
        index.UpsertTrack(new LibraryTrackEntry("t3", "c.mp3", "Calling You", ["Jevetta"], null, 240));
        index.UpsertTrack(new LibraryTrackEntry("t4", "d.mp3", "Dancing", ["ABBA"], null, 230));
        index.UpsertTrack(new LibraryTrackEntry("t5", "missing.mp3", "Zaginiony", ["Nikt"], null, 100));
        index.UpsertPlaylist(new SyncedPlaylistEntry(P1, "Rock", ["t2", "t1", "t5"]));
        index.UpsertPlaylist(new SyncedPlaylistEntry(P2, "Pop", ["t3", "t4"]));
        for (var i = 0; i < extraPlaylists; i++)
        {
            index.UpsertPlaylist(new SyncedPlaylistEntry($"https://open.spotify.com/playlist/X{i}", $"Extra {i:00}", ["t1"]));
        }

        return PlayerLibraryBuilder.Build(index, new AllExistResolver());
    }

    public static PlayerLibrary EmptyLibrary() => PlayerLibraryBuilder.Build(new LibraryIndex(), new AllExistResolver());
}

internal sealed class FakeLibraryProvider : IPlayerLibraryProvider
{
    public PlayerLibrary Library { get; set; }

    public int Loads { get; private set; }

    public FakeLibraryProvider(PlayerLibrary library) => Library = library;

    public Task<PlayerLibrary> LoadAsync(CancellationToken cancellationToken = default)
    {
        Loads++;
        return Task.FromResult(Library);
    }
}

internal sealed class FakeHistory : IPlaybackHistoryStore
{
    private readonly List<PlaybackHistoryEntry> _entries = [];

    public Task<IReadOnlyList<PlaybackHistoryEntry>> LoadAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PlaybackHistoryEntry>>(_entries.ToList());

    public Task<IReadOnlyList<PlaybackHistoryEntry>> RecordAsync(PlaybackHistoryEntry entry, CancellationToken cancellationToken = default)
    {
        _entries.RemoveAll(e => e.Kind == entry.Kind && e.ItemId == entry.ItemId);
        _entries.Insert(0, entry);
        return LoadAsync(cancellationToken);
    }

    public Task<IReadOnlyList<PlaybackHistoryEntry>> RecordPlaylistAsync(PlayerPlaylist playlist, CancellationToken cancellationToken = default) =>
        RecordAsync(new PlaybackHistoryEntry(PlaybackHistoryItemKind.Playlist, playlist.Id, playlist.Name, null, DateTimeOffset.UtcNow), cancellationToken);

    public Task<IReadOnlyList<PlaybackHistoryEntry>> RecordTrackAsync(PlayerTrack track, CancellationToken cancellationToken = default) =>
        RecordAsync(new PlaybackHistoryEntry(PlaybackHistoryItemKind.Track, track.TrackId, track.Title, null, DateTimeOffset.UtcNow), cancellationToken);

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        _entries.Clear();
        return Task.CompletedTask;
    }
}

/// <summary>Fałszywy odtwarzacz: zapamiętuje wywołania, ustawia stan i (jak Android) zapisuje historię.</summary>
internal sealed class FakePlaybackController : IPlaybackController
{
    private readonly IPlaybackHistoryStore? _history;

    public FakePlaybackController(IPlaybackHistoryStore? history = null) => _history = history;

    public List<string> Calls { get; } = [];

    public PlaybackStatus Status { get; private set; } = PlaybackStatus.Empty;

    public event EventHandler<PlaybackStatus>? StatusChanged;

    public void SetStatus(PlaybackStatus status)
    {
        Status = status;
        StatusChanged?.Invoke(this, status);
    }

    public static PlaybackStatus StatusOf(PlayerTrack track, string? sourcePlaylistId, bool playing = true,
        TimeSpan? position = null, TimeSpan? duration = null) =>
        new([track], 0, [0], position ?? TimeSpan.Zero, duration ?? track.Duration, playing, false, false,
            PlaybackRepeatMode.Off, sourcePlaylistId);

    public async Task PlayPlaylistAsync(PlayerPlaylist playlist, string? startTrackId = null, CancellationToken cancellationToken = default)
    {
        Calls.Add($"playlist:{playlist.Id}:{startTrackId}");
        if (_history is not null)
        {
            await _history.RecordPlaylistAsync(playlist, cancellationToken);
        }
    }

    public async Task PlayTrackAsync(PlayerTrack track, CancellationToken cancellationToken = default)
    {
        Calls.Add($"track:{track.TrackId}");
        if (_history is not null)
        {
            await _history.RecordTrackAsync(track, cancellationToken);
        }
    }

    public Task PauseAsync() => Record("pause");

    public Task ResumeAsync() => Record("resume");

    public Task TogglePlayPauseAsync() => Record("toggle");

    public Task NextAsync() => Record("next");

    public Task PreviousAsync() => Record("previous");

    public Task SeekAsync(TimeSpan position) => Record("seek");

    public Task SkipToQueueItemAsync(int queueIndex) => Record("skip");

    public Task SetShuffleAsync(bool enabled) => Record($"shuffle:{enabled}");

    public Task SetRepeatAsync(PlaybackRepeatMode mode) => Record("repeat");

    public Task RestoreAsync(CancellationToken cancellationToken = default) => Record("restore");

    private Task Record(string call)
    {
        Calls.Add(call);
        return Task.CompletedTask;
    }
}

internal sealed class FakeNavigator : MusicSync.AndroidApp.ViewModels.IPlayerNavigator
{
    public List<string> Calls { get; } = [];

    public Task OpenPlaylistAsync(string playlistId)
    {
        Calls.Add("playlist:" + playlistId);
        return Task.CompletedTask;
    }

    public Task OpenSearchAsync()
    {
        Calls.Add("search");
        return Task.CompletedTask;
    }

    public Task OpenNowPlayingAsync()
    {
        Calls.Add("nowplaying");
        return Task.CompletedTask;
    }
}

internal sealed class FixedLocalTime : TimeProvider
{
    private readonly DateTimeOffset _now;

    public FixedLocalTime(int hour) => _now = new DateTimeOffset(2026, 12, 6, hour, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}
