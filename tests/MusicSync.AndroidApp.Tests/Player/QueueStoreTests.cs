using MusicSync.AndroidApp.Services.Player;

namespace MusicSync.AndroidApp.Tests.Player;

public sealed class QueueStoreTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "MusicSync-MS42-Queue-" + Guid.NewGuid().ToString("N"));
    private readonly string _queuePath;

    public QueueStoreTests()
    {
        Directory.CreateDirectory(_tempRoot);
        _queuePath = Path.Combine(_tempRoot, "playback-queue.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Saved_snapshot_is_read_back_by_a_new_store_instance()
    {
        var snapshot = new PlaybackQueueSnapshot(
            PlaybackQueueSnapshot.CurrentVersion, "https://open.spotify.com/playlist/PL1", ["a", "b", "c"],
            CurrentIndex: 2, PositionMs: 61_250, Shuffle: true, ShuffleOrder: [2, 0, 1], PlaybackRepeatMode.Track);

        await new JsonPlaybackQueueStore(_queuePath).SaveAsync(snapshot);
        var loaded = await new JsonPlaybackQueueStore(_queuePath).LoadAsync();

        Assert.NotNull(loaded);
        Assert.Equal(snapshot.TrackIds, loaded.TrackIds);
        Assert.Equal(snapshot.ShuffleOrder, loaded.ShuffleOrder);
        Assert.Equal(snapshot with { TrackIds = loaded.TrackIds, ShuffleOrder = loaded.ShuffleOrder }, loaded);
        Assert.Contains("\"repeat\":\"track\"", await File.ReadAllTextAsync(_queuePath));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
    }

    [Fact]
    public async Task Missing_file_gives_null_and_clear_removes_the_file()
    {
        var store = new JsonPlaybackQueueStore(_queuePath);
        Assert.Null(await store.LoadAsync());

        await store.SaveAsync(new PlaybackQueueSnapshot(
            PlaybackQueueSnapshot.CurrentVersion, null, ["a"], 0, 0, false, [0], PlaybackRepeatMode.Off));
        await store.ClearAsync();

        Assert.False(File.Exists(_queuePath));
        Assert.Null(await store.LoadAsync());
    }

    [Theory]
    [InlineData("{ to nie jest json")]
    [InlineData("")]
    // Kompletny zapis z nieznanym trybem powtarzania (np. z nowszej wersji aplikacji).
    [InlineData("{\"version\":1,\"sourcePlaylistId\":null,\"trackIds\":[\"a\"],\"currentIndex\":0,\"positionMs\":0,\"shuffle\":false,\"shuffleOrder\":[0],\"repeat\":\"album\"}")]
    // Zapis bez wymaganego pola.
    [InlineData("{\"version\":1,\"currentIndex\":0,\"positionMs\":0,\"shuffle\":false,\"shuffleOrder\":[0],\"repeat\":\"off\"}")]
    public async Task Corrupted_file_is_moved_aside_and_gives_null_instead_of_crashing(string content)
    {
        await File.WriteAllTextAsync(_queuePath, content);
        var store = new JsonPlaybackQueueStore(_queuePath);

        Assert.Null(await store.LoadAsync());

        Assert.False(File.Exists(_queuePath));
        Assert.Single(Directory.GetFiles(_tempRoot, "playback-queue.json.bad-*"));
    }

    [Fact]
    public async Task Snapshot_of_another_version_is_ignored()
    {
        await File.WriteAllTextAsync(_queuePath,
            "{\"version\":2,\"sourcePlaylistId\":null,\"trackIds\":[\"a\"],\"currentIndex\":0,\"positionMs\":0,\"shuffle\":false,\"shuffleOrder\":[0],\"repeat\":\"off\"}");

        Assert.Null(await new JsonPlaybackQueueStore(_queuePath).LoadAsync());
        // Poprawny plik innej wersji nie jest uszkodzony — zostaje na miejscu.
        Assert.True(File.Exists(_queuePath));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.bad-*"));
    }
}
