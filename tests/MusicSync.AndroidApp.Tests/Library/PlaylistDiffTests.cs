using MusicSync.AndroidApp.Services;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Tests.Library;

public sealed class PlaylistDiffTests
{
    private const string Playlist1Url = "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC";
    private const string Playlist2Url = "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M";

    [Fact]
    public void Compute_on_empty_index_schedules_all_tracks_for_download()
    {
        var index = new LibraryIndex();
        var snapshot = new PlaylistSnapshotResponse(
            Playlist1Url + "?si=abc",
            "Road Trip",
            [Track("t1", "One"), Track("t2", "Two"), Track("t1", "One")]);

        var diff = PlaylistDiff.Compute(index, snapshot);

        Assert.Equal(["t1", "t2"], diff.TracksToDownload.Select(t => t.TrackId));
        Assert.Empty(diff.ReusedFromLibrary);
        Assert.Equal(["t1", "t2"], diff.AddedTrackIds);
        Assert.Empty(diff.RemovedTrackIds);
        Assert.Equal(["t1", "t2", "t1"], diff.OrderedTrackIds);
        Assert.True(diff.PlaylistFileChanged);
    }

    [Fact]
    public void Compute_detects_added_and_removed_tracks_without_redownloading_existing()
    {
        var index = CreateIndexWith(
            [("t1", "A - 1.mp3"), ("t2", "B - 2.mp3")],
            (Playlist1Url, "Mix", ["t1", "t2"]));

        var snapshot = new PlaylistSnapshotResponse(Playlist1Url, "Mix", [Track("t2", "2"), Track("t3", "3")]);

        var diff = PlaylistDiff.Compute(index, snapshot);

        Assert.Equal(["t3"], diff.TracksToDownload.Select(t => t.TrackId));
        Assert.Empty(diff.ReusedFromLibrary);
        Assert.Equal(["t3"], diff.AddedTrackIds);
        Assert.Equal(["t1"], diff.RemovedTrackIds);
        Assert.Equal(["t2", "t3"], diff.OrderedTrackIds);
        Assert.True(diff.OrderChanged);
        Assert.True(diff.PlaylistFileChanged);
    }

    [Fact]
    public void Compute_reuses_track_already_in_library_from_another_playlist_without_downloading()
    {
        // Utwór t_shared został już pobrany przy synchronizacji Playlist2Url, nie było go wcześniej na Playlist1Url.
        var index = CreateIndexWith(
            [("t1", "A - 1.mp3"), ("t_shared", "S - Shared.mp3")],
            (Playlist1Url, "P1", ["t1"]),
            (Playlist2Url, "P2", ["t_shared"]));

        var snapshot = new PlaylistSnapshotResponse(
            Playlist1Url,
            "P1",
            [Track("t1", "1"), Track("t_shared", "Shared"), Track("t_brand_new", "New")]);

        var diff = PlaylistDiff.Compute(index, snapshot);

        Assert.Equal(["t_brand_new"], diff.TracksToDownload.Select(t => t.TrackId));
        Assert.Equal(["t_shared"], diff.ReusedFromLibrary.Select(t => t.TrackId));
        Assert.Equal(["t_shared", "t_brand_new"], diff.AddedTrackIds);
        Assert.Empty(diff.RemovedTrackIds);
        Assert.True(diff.PlaylistFileChanged);
    }

    [Fact]
    public void Compute_detects_reorder_only_and_unchanged_playlist()
    {
        var index = CreateIndexWith(
            [("t1", "A.mp3"), ("t2", "B.mp3")],
            (Playlist1Url, "Order", ["t1", "t2"]));

        var reordered = PlaylistDiff.Compute(
            index,
            new PlaylistSnapshotResponse(Playlist1Url, "Order", [Track("t2", "B"), Track("t1", "A")]));

        Assert.Empty(reordered.TracksToDownload);
        Assert.Empty(reordered.AddedTrackIds);
        Assert.Empty(reordered.RemovedTrackIds);
        Assert.True(reordered.OrderChanged);
        Assert.True(reordered.PlaylistFileChanged);
        Assert.Equal(["t2", "t1"], reordered.OrderedTrackIds);

        var identical = PlaylistDiff.Compute(
            index,
            new PlaylistSnapshotResponse(Playlist1Url + "?si=xyz", "Order", [Track("t1", "A"), Track("t2", "B")]));

        Assert.Empty(identical.TracksToDownload);
        Assert.False(identical.OrderChanged);
        Assert.False(identical.PlaylistFileChanged);
    }

    [Fact]
    public void Compute_marks_playlist_file_changed_when_previous_track_is_missing_from_library()
    {
        // Utwór t2 był już na playliście, ale wcześniejsze pobieranie się nie powiodło (brak pliku t2 w indeksie).
        var index = CreateIndexWith(
            [("t1", "A - 1.mp3")],
            (Playlist1Url, "Mix", ["t1", "t2"]));

        var snapshot = new PlaylistSnapshotResponse(Playlist1Url, "Mix", [Track("t1", "1"), Track("t2", "2")]);

        var diff = PlaylistDiff.Compute(index, snapshot);

        Assert.Equal(["t2"], diff.TracksToDownload.Select(t => t.TrackId));
        Assert.Empty(diff.AddedTrackIds);
        Assert.Empty(diff.RemovedTrackIds);
        Assert.False(diff.OrderChanged);
        Assert.True(diff.PlaylistFileChanged);
    }

    private static LibraryIndex CreateIndexWith(
        IEnumerable<(string Id, string FileName)> tracks,
        params (string Url, string Name, List<string> TrackIds)[] playlists)
    {
        var index = new LibraryIndex();
        foreach (var (id, fileName) in tracks)
        {
            index.UpsertTrack(new LibraryTrackEntry(id, fileName, id, ["Artist"]));
        }

        foreach (var (url, name, ids) in playlists)
        {
            index.UpsertPlaylist(new SyncedPlaylistEntry(url, name, ids));
        }

        return index;
    }

    private static PlaylistTrackDto Track(string id, string title) =>
        new(id, title, ["Artist"], "Album", 180);
}
