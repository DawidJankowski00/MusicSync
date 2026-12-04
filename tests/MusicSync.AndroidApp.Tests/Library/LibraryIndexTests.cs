using System.Text.Json;
using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp.Tests.Library;

public sealed class LibraryIndexTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "musicsync-library-index-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAsync_returns_empty_index_when_file_does_not_exist()
    {
        var store = new JsonLibraryIndexStore(Path.Combine(_tempDir, "nested", "library-index.json"));

        var index = await store.LoadAsync();

        Assert.Empty(index.Tracks);
        Assert.Empty(index.Playlists);
        Assert.Empty(index.GetUnassignedTracks());
    }

    [Fact]
    public async Task SaveAsync_and_LoadAsync_round_trip_tracks_and_playlists_in_temp_directory()
    {
        var path = Path.Combine(_tempDir, "nested", "library-index.json");
        var store = new JsonLibraryIndexStore(path);
        var index = new LibraryIndex();
        var syncedAt = new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero);

        index.UpsertTrack(new LibraryTrackEntry(
            "4uLU6hMCjMI75M1A2tKUQC",
            "Artysta - Łąka.mp3",
            "Łąka",
            ["Artysta", "Gość"],
            "Album Żółć",
            195,
            2_048_576,
            "abc123",
            syncedAt));
        index.UpsertPlaylist(new SyncedPlaylistEntry(
            "https://open.spotify.com/intl-pl/playlist/6XrnWzz8pX8GdbAyceGoQC/?si=share123",
            "Rower",
            ["4uLU6hMCjMI75M1A2tKUQC"],
            syncedAt,
            LastAddedCount: 1,
            LastRemovedCount: 0,
            FileName: "Rower.m3u8"));

        await store.SaveAsync(index);
        var loaded = await store.LoadAsync();

        Assert.True(loaded.TryGetTrack("4uLU6hMCjMI75M1A2tKUQC", out var track));
        Assert.NotNull(track);
        Assert.Equal("Artysta - Łąka.mp3", track.FileName);
        Assert.Equal(["Artysta", "Gość"], track.Artists);
        Assert.Equal("Album Żółć", track.Album);
        Assert.Equal(195, track.DurationSeconds);

        var playlist = loaded.FindPlaylistByUrl("https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC?si=other");
        Assert.NotNull(playlist);
        Assert.Equal("Rower", playlist.Name);
        Assert.Equal(["4uLU6hMCjMI75M1A2tKUQC"], playlist.TrackIds);
        Assert.Equal("Rower.m3u8", playlist.FileName);
        Assert.Empty(loaded.GetUnassignedTracks());
    }

    [Fact]
    public void UpsertPlaylist_normalizes_url_so_resharing_updates_existing_entry()
    {
        var index = new LibraryIndex();
        index.UpsertPlaylist(new SyncedPlaylistEntry("https://open.spotify.com/playlist/abc?si=111", "Stara", ["t1"]));
        index.UpsertPlaylist(new SyncedPlaylistEntry("https://open.spotify.com/intl-pl/playlist/abc/", "Nowa", ["t1", "t2"]));

        var single = Assert.Single(index.Playlists);
        Assert.Equal("https://open.spotify.com/playlist/abc", single.Url);
        Assert.Equal("Nowa", single.Name);
        Assert.Equal(["t1", "t2"], single.TrackIds);
    }

    [Fact]
    public void GetUnassignedTracks_returns_only_tracks_not_present_on_any_synced_playlist()
    {
        var index = new LibraryIndex();
        index.UpsertTrack(new LibraryTrackEntry("t1", "A - 1.mp3", "1", ["A"]));
        index.UpsertTrack(new LibraryTrackEntry("t2", "B - 2.mp3", "2", ["B"]));
        index.UpsertTrack(new LibraryTrackEntry("t3", "C - 3.mp3", "3", ["C"]));

        index.UpsertPlaylist(new SyncedPlaylistEntry("https://open.spotify.com/playlist/p1", "P1", ["t1", "t2"]));
        index.UpsertPlaylist(new SyncedPlaylistEntry("https://open.spotify.com/playlist/p2", "P2", ["t2"]));

        // Gdy t1 znika z P1, trafia na listę bez playlisty; t2 nadal jest w P2, a t3 nie jest nigdzie.
        index.UpsertPlaylist(new SyncedPlaylistEntry("https://open.spotify.com/playlist/p1", "P1", []));

        var unassigned = index.GetUnassignedTracks();

        Assert.Equal(["t1", "t3"], unassigned.Select(t => t.TrackId));
        Assert.True(index.ContainsTrack("t1"));
    }

    [Fact]
    public async Task LoadAsync_moves_corrupted_json_aside_and_throws_LibraryIndexCorruptedException()
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "library-index.json");
        await File.WriteAllTextAsync(path, "{ broken json");
        var store = new JsonLibraryIndexStore(path);

        var ex = await Assert.ThrowsAsync<LibraryIndexCorruptedException>(() => store.LoadAsync());

        Assert.False(File.Exists(path));
        Assert.True(File.Exists(ex.BackupFilePath));
        Assert.StartsWith("library-index.json.bad-", Path.GetFileName(ex.BackupFilePath), StringComparison.Ordinal);
        Assert.Equal("{ broken json", await File.ReadAllTextAsync(ex.BackupFilePath));
        Assert.IsType<JsonException>(ex.InnerException);
    }

    [Fact]
    public void Playlist_lookup_and_upsert_are_case_sensitive_on_spotify_playlist_id()
    {
        var index = new LibraryIndex();
        const string upperUrl = "https://open.spotify.com/playlist/AbCdEfGhIjKlMnOpQrStUv";
        const string lowerUrl = "https://open.spotify.com/playlist/abcdefghijklmnopqrstuv";

        index.UpsertPlaylist(new SyncedPlaylistEntry(upperUrl, "Upper", ["t1"]));
        index.UpsertPlaylist(new SyncedPlaylistEntry(lowerUrl, "Lower", ["t2"]));

        Assert.Equal(2, index.Playlists.Count);
        Assert.Equal("Upper", index.FindPlaylistByUrl("HTTPS://OPEN.SPOTIFY.COM/playlist/AbCdEfGhIjKlMnOpQrStUv")?.Name);
        Assert.Equal("Lower", index.FindPlaylistByUrl(lowerUrl)?.Name);
    }
}
