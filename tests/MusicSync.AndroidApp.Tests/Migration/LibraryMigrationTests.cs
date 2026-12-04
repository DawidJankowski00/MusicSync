using MusicSync.AndroidApp.Services;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Tests.Migration;

public sealed class LibraryMigrationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "musicsync-migration-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void Build_detects_only_legacy_subfolders_and_ignores_All_and_outside_paths()
    {
        var rows = new List<MediaStoreAudioRow>
        {
            new(1, "Music/MusicSync/All/", "Existing - Track.mp3", 1000, "Track", "Existing"),
            new(2, "Music/MusicSync/", "RootLevel.mp3", 900, "RootLevel", "Unknown"),
            new(3, "Music/OtherApp/", "Ignore.mp3", 800, "Ignore", "Other"),
            new(4, "Music/MusicSync/tmp1/", "Artist A - Song 1.mp3", 1200, "Song 1", "Artist A"),
            new(5, "Music\\MusicSync\\Road Trip\\", "Artist B - Song 2.mp3", 1500, "Song 2", "Artist B")
        };

        var plan = LibraryMigrationPlan.Build(rows, new LibraryIndex());

        Assert.True(plan.HasWork);
        Assert.Equal(2, plan.Moves.Count);
        Assert.Empty(plan.DuplicateDeletes);
        Assert.DoesNotContain(plan.Moves, m => m.SourceFolder.Equals("All", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(["Road Trip", "tmp1"], plan.Playlists.Select(p => p.FolderName).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void Build_deduplicates_identical_tracks_across_two_legacy_folders_and_existing_All()
    {
        var index = new LibraryIndex();
        index.UpsertTrack(new LibraryTrackEntry("spotifyAllId1234567890", "Shared In All.mp3", "In All", ["Shared"]));

        var rows = new List<MediaStoreAudioRow>
        {
            new(10, "Music/MusicSync/All/", "Shared In All.mp3", 2048, "In All", "Shared"),
            new(11, "Music/MusicSync/tmp1/", "Shared In All.mp3", 2048, "In All", "Shared"),
            new(12, "Music/MusicSync/tmp1/", "Artysta - Utwór Jeden.mp3", 3072, "Utwór Jeden", "Artysta"),
            new(13, "Music/MusicSync/tmp2/", "Artysta - Utwór Jeden.mp3", 3072, "Utwór Jeden", "Artysta"),
            new(14, "Music/MusicSync/tmp2/", "Artysta - Utwór Dwa.mp3", 4096, "Utwór Dwa", "Artysta")
        };

        var plan = LibraryMigrationPlan.Build(rows, index);

        // Tylko "Utwór Jeden" (pierwszy raz) i "Utwór Dwa" wymagają przeniesienia; duplikaty idą do usunięcia.
        Assert.Equal(["Artysta - Utwór Jeden.mp3", "Artysta - Utwór Dwa.mp3"], plan.Moves.Select(m => m.TargetFileName));
        Assert.Collection(
            plan.DuplicateDeletes,
            dupAll =>
            {
                Assert.Equal(11, dupAll.MediaStoreId);
                Assert.Equal("tmp1", dupAll.SourceFolder);
                Assert.Equal("spotifyAllId1234567890", dupAll.KeptTrackId);
            },
            dupTmp =>
            {
                Assert.Equal(13, dupTmp.MediaStoreId);
                Assert.Equal("tmp2", dupTmp.SourceFolder);
                Assert.Equal("Artysta - Utwór Jeden.mp3", dupTmp.KeptLibraryFileName);
            });

        var tmp1 = Assert.Single(plan.Playlists, p => p.FolderName == "tmp1");
        Assert.Equal([LibraryMigrationPlan.BuildLegacyTrackId("Artysta - Utwór Jeden.mp3"), "spotifyAllId1234567890"], tmp1.TrackIds);

        var tmp2 = Assert.Single(plan.Playlists, p => p.FolderName == "tmp2");
        Assert.Equal(
            [LibraryMigrationPlan.BuildLegacyTrackId("Artysta - Utwór Dwa.mp3"), LibraryMigrationPlan.BuildLegacyTrackId("Artysta - Utwór Jeden.mp3")],
            tmp2.TrackIds);
    }

    [Fact]
    public void Build_disambiguates_same_filename_with_different_size_instead_of_dropping_track()
    {
        var rows = new List<MediaStoreAudioRow>
        {
            new(1, "Music/MusicSync/All/", "Artist - Mix.mp3", 1000, "Mix", "Artist"),
            new(2, "Music/MusicSync/tmp1/", "Artist - Mix.mp3", 2500, "Mix", "Artist")
        };

        var plan = LibraryMigrationPlan.Build(rows, new LibraryIndex());

        Assert.Empty(plan.DuplicateDeletes);
        var move = Assert.Single(plan.Moves);
        Assert.Equal("Artist - Mix (2).mp3", move.TargetFileName);
    }

    [Fact]
    public async Task Crash_midway_and_rerun_preserves_all_tracks_and_writes_complete_m3u8()
    {
        var indexPath = Path.Combine(_tempDir, "library-index.json");
        var indexStore = new JsonLibraryIndexStore(indexPath);

        var mediaStore = new FakeMigrationMediaStore(
        [
            new(1, "Music/MusicSync/tmp1/", "Artist A - First.mp3", 1111, "First", "Artist A", "Alb1", 100),
            new(2, "Music/MusicSync/tmp1/", "Artist B - Second.mp3", 2222, "Second", "Artist B", "Alb2", 200),
            new(3, "Music/MusicSync/tmp2/", "Artist A - First.mp3", 1111, "First", "Artist A", "Alb1", 100)
        ])
        {
            FailAfterMoves = 0 // Błąd przeniesienia 1. pliku: nie wolno skasować duplikatu z tmp2!
        };

        var zeroReport = await LibraryMigrationRunner.RunAsync(mediaStore, indexStore);
        Assert.True(zeroReport.HadWork);
        Assert.Equal(0, zeroReport.MovedCount);
        Assert.Equal(0, zeroReport.DeduplicatedCount);
        Assert.Contains(mediaStore.Rows, r => r.MediaStoreId == 3 && r.RelativePath == "Music/MusicSync/tmp2/");

        // Drugie uruchomienie: pierwszy plik przechodzi do All/, drugi nadal się przerywa — indeks zachowuje pierwszy.
        mediaStore.FailAfterMoves = 1;
        var firstReport = await LibraryMigrationRunner.RunAsync(mediaStore, indexStore);
        Assert.True(firstReport.HadWork);
        Assert.Equal(1, firstReport.MovedCount);
        Assert.Equal(1, firstReport.DeduplicatedCount); // Duplikat #3 dotyczył pliku #1, który bezpiecznie trafił do All/.
        Assert.NotEmpty(firstReport.Errors);
        Assert.Contains(mediaStore.Rows, r => r.MediaStoreId == 1 && r.RelativePath == "Music/MusicSync/All/");
        Assert.Contains(mediaStore.Rows, r => r.MediaStoreId == 2 && r.RelativePath == "Music/MusicSync/tmp1/");

        // Trzecie uruchomienie (po restarcie aplikacji) kończy migrację bez utraty pierwszego utworu.
        mediaStore.FailAfterMoves = int.MaxValue;
        var secondReport = await LibraryMigrationRunner.RunAsync(mediaStore, indexStore);

        Assert.True(secondReport.HadWork);
        Assert.Equal(1, secondReport.MovedCount);
        Assert.Equal(0, secondReport.DeduplicatedCount);
        Assert.Equal(1, secondReport.PlaylistsWritten); // tmp1.m3u8 przepisane teraz z oboma utworami; tmp2 było gotowe.
        Assert.Empty(secondReport.Errors);

        // W bibliotece All/ są dokładnie 2 unikalne pliki, brak plików w tmp1/ i tmp2/.
        Assert.Equal(2, mediaStore.Rows.Count);
        Assert.All(mediaStore.Rows, r => Assert.Equal("Music/MusicSync/All/", r.RelativePath));

        // Oba .m3u8 zawierają przeniesione ścieżki względne do All/.
        Assert.True(mediaStore.Playlists.TryGetValue("tmp1.m3u8", out var tmp1M3u));
        Assert.Contains("All/Artist A - First.mp3", tmp1M3u, StringComparison.Ordinal);
        Assert.Contains("All/Artist B - Second.mp3", tmp1M3u, StringComparison.Ordinal);

        Assert.True(mediaStore.Playlists.TryGetValue("tmp2.m3u8", out var tmp2M3u));
        Assert.Contains("All/Artist A - First.mp3", tmp2M3u, StringComparison.Ordinal);

        // Kolejne uruchomienie jest bezpiecznym no-op.
        var thirdReport = await LibraryMigrationRunner.RunAsync(mediaStore, indexStore);
        Assert.False(thirdReport.HadWork);
        Assert.Equal(0, thirdReport.MovedCount);
        Assert.Equal(0, thirdReport.DeduplicatedCount);
        Assert.Equal(0, thirdReport.PlaylistsWritten);
    }

    [Fact]
    public void ReconcileWithSnapshot_backfills_real_spotify_trackIds_by_artist_and_title_and_prevents_redownload()
    {
        var index = new LibraryIndex();
        var legacy1 = LibraryMigrationPlan.BuildLegacyTrackId("Artist - Song- 'Live'.mp3");
        var legacy2 = LibraryMigrationPlan.BuildLegacyTrackId("AC_DC - Who Made Who_.mp3");
        var url = "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC";

        index.UpsertTrack(new LibraryTrackEntry(legacy1, "Artist - Song- 'Live'.mp3", "Song- 'Live'", ["Artist"], SizeBytes: 1200));
        index.UpsertTrack(new LibraryTrackEntry(legacy2, "AC_DC - Who Made Who_.mp3", "Who Made Who_", ["AC_DC"], SizeBytes: 1300));
        index.UpsertPlaylist(new SyncedPlaylistEntry(url, "tmp1", [legacy1, legacy2], FileName: "tmp1.m3u8"));

        var snapshot = new PlaylistSnapshotResponse(
            url,
            "tmp1",
            [
                new PlaylistTrackDto("748InvlEYQiWTVFQN1okdX", "Song: \"Live\"", ["Artist"], "Live Album", 210),
                new PlaylistTrackDto("0gpptdXKVTjZITyUmNUQuZ", "Who Made Who?", ["AC/DC"], "Who Made Who", 207)
            ]);

        var reconciled = LegacyTrackMatcher.ReconcileWithSnapshot(index, snapshot);

        Assert.Equal("748InvlEYQiWTVFQN1okdX", reconciled.MatchedLegacyToSpotifyIds[legacy1]);
        Assert.Equal("0gpptdXKVTjZITyUmNUQuZ", reconciled.MatchedLegacyToSpotifyIds[legacy2]);
        Assert.False(index.ContainsTrack(legacy1));
        Assert.False(index.ContainsTrack(legacy2));
        Assert.True(index.TryGetTrack("748InvlEYQiWTVFQN1okdX", out var entry1));
        Assert.Equal("Artist - Song- 'Live'.mp3", entry1!.FileName);
        Assert.Equal(1200, entry1.SizeBytes);

        // Po uzgodnieniu diff nie planuje ponownego pobierania żadnego ze zmigrowanych utworów.
        var diff = PlaylistDiff.Compute(index, snapshot);
        Assert.Empty(diff.TracksToDownload);
        Assert.Empty(diff.RemovedTrackIds);
        Assert.False(diff.PlaylistFileChanged);
    }

    [Fact]
    public void ReconcileWithSnapshot_skips_ambiguous_matches_without_corrupting_index()
    {
        var index = new LibraryIndex();
        var legacyId = LibraryMigrationPlan.BuildLegacyTrackId("Artist - Same Title.mp3");
        index.UpsertTrack(new LibraryTrackEntry(legacyId, "Artist - Same Title.mp3", "Same Title", ["Artist"]));
        index.UpsertPlaylist(new SyncedPlaylistEntry("legacy-folder:tmp1", "tmp1", [legacyId]));

        var snapshot = new PlaylistSnapshotResponse(
            "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC",
            "tmp1",
            [
                new PlaylistTrackDto("id11111111111111111111", "Same Title", ["Artist"]),
                new PlaylistTrackDto("id22222222222222222222", "Same Title", ["Artist"])
            ]);

        var reconciled = LegacyTrackMatcher.ReconcileWithSnapshot(index, snapshot);

        Assert.Empty(reconciled.MatchedLegacyToSpotifyIds);
        Assert.True(index.ContainsTrack(legacyId));
    }

    [Fact]
    public void ParseArtistAndTitle_avoids_duplicating_artist_when_mediastore_uses_filename_stem_as_title()
    {
        var row = new MediaStoreAudioRow(
            1,
            "Music/MusicSync/tmp1/",
            "pinkinthecup - Call Me Baby - Luxons Remix.mp3",
            33360,
            Title: "pinkinthecup - Call Me Baby - Luxons Remix",
            Artist: "<unknown>");

        var (artists, title) = LibraryMigrationPlan.ParseArtistAndTitle(row);

        Assert.Equal(["pinkinthecup"], artists);
        Assert.Equal("Call Me Baby - Luxons Remix", title);
    }

    private sealed class FakeMigrationMediaStore(IEnumerable<MediaStoreAudioRow> initialRows) : ILibraryMigrationMediaStore
    {
        private int _movesExecuted;

        public List<MediaStoreAudioRow> Rows { get; } = [.. initialRows];

        public Dictionary<string, string> Playlists { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int FailAfterMoves { get; set; } = int.MaxValue;

        public Task<IReadOnlyList<MediaStoreAudioRow>> QueryMusicSyncAudioAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<MediaStoreAudioRow>>(Rows.ToList());

        public Task<string> MoveAudioToLibraryAsync(
            long mediaStoreId,
            string targetFileName,
            CancellationToken cancellationToken = default)
        {
            if (_movesExecuted >= FailAfterMoves)
            {
                throw new IOException("Symulowane przerwanie migracji w połowie.");
            }

            var idx = Rows.FindIndex(r => r.MediaStoreId == mediaStoreId);
            if (idx < 0)
            {
                throw new IOException($"Brak wiersza {mediaStoreId}.");
            }

            _movesExecuted++;
            Rows[idx] = Rows[idx] with
            {
                RelativePath = "Music/MusicSync/All/",
                FileName = targetFileName
            };
            return Task.FromResult(targetFileName);
        }

        public Task<bool> DeleteAudioAsync(long mediaStoreId, CancellationToken cancellationToken = default)
        {
            var removed = Rows.RemoveAll(r => r.MediaStoreId == mediaStoreId);
            return Task.FromResult(removed > 0);
        }

        public Task<string> WritePlaylistAsync(
            string fileName,
            string content,
            CancellationToken cancellationToken = default)
        {
            Playlists[fileName] = content;
            return Task.FromResult(fileName);
        }
    }
}
