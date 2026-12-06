using MusicSync.AndroidApp.Services.Player;

namespace MusicSync.AndroidApp.Tests.Player;

public sealed class HistoryTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "MusicSync-MS41-History-" + Guid.NewGuid().ToString("N"));
    private readonly string _historyPath;

    public HistoryTests()
    {
        Directory.CreateDirectory(_tempRoot);
        _historyPath = Path.Combine(_tempRoot, "playback-history.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Records_newest_first_and_persists_playlists_and_tracks_in_json()
    {
        var clock = new SteppingTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var store = new JsonPlaybackHistoryStore(_historyPath, timeProvider: clock);

        var playlist = new PlayerPlaylist(
            "https://open.spotify.com/playlist/PL1",
            "Poranne",
            "https://open.spotify.com/playlist/PL1",
            [new PlayerTrack("t1", "Utwór 1", ["Autor"], null, TimeSpan.FromSeconds(100), "a.mp3", Path.Combine(_tempRoot, "a.mp3"), false)]);
        var track = playlist.Tracks[0];

        await store.RecordPlaylistAsync(playlist);
        await store.RecordTrackAsync(track);

        var reloaded = new JsonPlaybackHistoryStore(_historyPath);
        var entries = await reloaded.LoadAsync();

        Assert.Equal(2, entries.Count);
        Assert.Equal(PlaybackHistoryItemKind.Track, entries[0].Kind);
        Assert.Equal("t1", entries[0].ItemId);
        Assert.Equal(PlaybackHistoryItemKind.Playlist, entries[1].Kind);
        Assert.Equal("https://open.spotify.com/playlist/PL1", entries[1].ItemId);
    }

    [Fact]
    public async Task Replaying_item_moves_it_to_top_without_duplicates_while_distinguishing_playlist_from_track()
    {
        var clock = new SteppingTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var store = new JsonPlaybackHistoryStore(_historyPath, timeProvider: clock);

        await store.RecordAsync(new PlaybackHistoryEntry(PlaybackHistoryItemKind.Playlist, "https://open.spotify.com/playlist/A?si=1", "Lista A", "3 utworów", clock.GetUtcNow()));
        await store.RecordAsync(new PlaybackHistoryEntry(PlaybackHistoryItemKind.Track, "shared-id", "Utwór", "Wykonawca", clock.GetUtcNow()));
        await store.RecordAsync(new PlaybackHistoryEntry(PlaybackHistoryItemKind.Playlist, "shared-id", "Playlista o tym samym ID", "1 utworów", clock.GetUtcNow()));
        var recorded = await store.RecordAsync(new PlaybackHistoryEntry(PlaybackHistoryItemKind.Playlist, "https://open.spotify.com/playlist/A", "Lista A (zaktualizowana)", "4 utworów", clock.GetUtcNow()));

        Assert.Equal(3, recorded.Count);
        var entries = await store.LoadAsync();

        Assert.Equal(3, entries.Count);
        Assert.Equal("https://open.spotify.com/playlist/A", entries[0].ItemId);
        Assert.Equal("Lista A (zaktualizowana)", entries[0].Title);
        Assert.Equal(["shared-id", "shared-id"], [entries[1].ItemId, entries[2].ItemId]);
        Assert.Equal([PlaybackHistoryItemKind.Playlist, PlaybackHistoryItemKind.Track], [entries[1].Kind, entries[2].Kind]);
    }

    [Fact]
    public async Task Enforces_default_limit_of_twenty_entries_keeping_newest()
    {
        var clock = new SteppingTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var store = new JsonPlaybackHistoryStore(_historyPath, timeProvider: clock);

        IReadOnlyList<PlaybackHistoryEntry> recorded = [];
        for (var i = 1; i <= 25; i++)
        {
            recorded = await store.RecordAsync(new PlaybackHistoryEntry(
                PlaybackHistoryItemKind.Track,
                $"t{i}",
                $"Utwór {i}",
                "Wykonawca",
                clock.GetUtcNow()));
        }

        Assert.Equal(JsonPlaybackHistoryStore.DefaultMaxEntries, recorded.Count);
        var entries = await store.LoadAsync();

        Assert.Equal(JsonPlaybackHistoryStore.DefaultMaxEntries, entries.Count);
        Assert.Equal("t25", entries[0].ItemId);
        Assert.Equal("t6", entries[^1].ItemId);
        Assert.DoesNotContain(entries, e => e.ItemId == "t5");
    }

    [Theory]
    [InlineData("{ broken json !!!")]
    [InlineData("")]
    public async Task Corrupted_file_is_backed_up_returns_empty_and_recovers_on_next_record(string corruptedContent)
    {
        await File.WriteAllTextAsync(_historyPath, corruptedContent);

        var store = new JsonPlaybackHistoryStore(_historyPath);
        var entries = await store.LoadAsync();

        Assert.Empty(entries);
        Assert.False(File.Exists(_historyPath));
        var backups = Directory.GetFiles(_tempRoot, "playback-history.json.bad-*");
        Assert.Single(backups);

        await store.RecordAsync(new PlaybackHistoryEntry(
            PlaybackHistoryItemKind.Track,
            "t1",
            "Odzyskany",
            null,
            DateTimeOffset.UtcNow));

        var recovered = await store.LoadAsync();
        Assert.Equal("t1", Assert.Single(recovered).ItemId);
    }

    private sealed class SteppingTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow()
        {
            _now = _now.AddSeconds(1);
            return _now;
        }
    }
}
