using System.Globalization;
using System.Text.Json;

namespace MusicSync.Shared.Tests;

/// <summary>
/// Sprawdza kontrakt JSON nowych pól i modeli dla składu playlist oraz zgodność wstecz ze starym JSON.
/// </summary>
public sealed class PlaylistContractTests
{
    private const string Sha256 =
        "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

    private static readonly Guid JobId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    [Fact]
    public void PlaylistSnapshotResponse_round_trips_with_camelCase_names()
    {
        var snapshot = new PlaylistSnapshotResponse(
            "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC",
            "Wieczorna Jazda ąćęłńóśźż",
            [
                new PlaylistTrackDto("4uLU6hMCjMI75M1A2tKUQC", "Never Gonna Give You Up", ["Rick Astley"], "Whenever You Need Somebody", 213),
                new PlaylistTrackDto("11dFghVXANMlKmJXsNCbNl", "Cut To The Feeling", ["Carly Rae Jepsen", "Guest"], null, null)
            ]);

        var json = JsonSerializer.Serialize(snapshot, MusicSyncJson.Options);
        Assert.Contains("\"url\":", json, StringComparison.Ordinal);
        Assert.Contains("\"name\":", json, StringComparison.Ordinal);
        Assert.Contains("\"tracks\":", json, StringComparison.Ordinal);
        Assert.Contains("\"trackId\":\"4uLU6hMCjMI75M1A2tKUQC\"", json, StringComparison.Ordinal);
        Assert.Contains("\"artists\":[\"Rick Astley\"]", json, StringComparison.Ordinal);
        Assert.Contains("\"album\":\"Whenever You Need Somebody\"", json, StringComparison.Ordinal);
        Assert.Contains("\"durationSeconds\":213", json, StringComparison.Ordinal);

        var deserialized = JsonSerializer.Deserialize<PlaylistSnapshotResponse>(json, MusicSyncJson.Options);
        Assert.NotNull(deserialized);
        Assert.Equal(snapshot.Url, deserialized.Url);
        Assert.Equal(snapshot.Name, deserialized.Name);
        Assert.Equal(2, deserialized.Tracks.Count);
        Assert.Equal("4uLU6hMCjMI75M1A2tKUQC", deserialized.Tracks[0].TrackId);
        Assert.Equal("Never Gonna Give You Up", deserialized.Tracks[0].Title);
        Assert.Equal(["Rick Astley"], deserialized.Tracks[0].Artists);
        Assert.Equal("Whenever You Need Somebody", deserialized.Tracks[0].Album);
        Assert.Equal(213, deserialized.Tracks[0].DurationSeconds);
        Assert.Equal(["Carly Rae Jepsen", "Guest"], deserialized.Tracks[1].Artists);
        Assert.Null(deserialized.Tracks[1].Album);
        Assert.Null(deserialized.Tracks[1].DurationSeconds);
    }

    [Fact]
    public void PlaylistSnapshotResponse_accepts_empty_track_list()
    {
        const string json = """{"url":"https://open.spotify.com/playlist/1","name":"Pusta","tracks":[]}""";

        var deserialized = JsonSerializer.Deserialize<PlaylistSnapshotResponse>(json, MusicSyncJson.Options);

        Assert.NotNull(deserialized);
        Assert.Empty(deserialized.Tracks);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"name":"Mix","tracks":[]}""")]
    [InlineData("""{"url":"https://open.spotify.com/playlist/1","tracks":[]}""")]
    [InlineData("""{"url":"https://open.spotify.com/playlist/1","name":"Mix"}""")]
    [InlineData("""{"url":null,"name":"Mix","tracks":[]}""")]
    [InlineData("""{"url":"https://open.spotify.com/playlist/1","name":null,"tracks":[]}""")]
    [InlineData("""{"url":"https://open.spotify.com/playlist/1","name":"Mix","tracks":null}""")]
    public void PlaylistSnapshotResponse_rejects_missing_or_null_required_fields(string json)
    {
        Assert.Throws<JsonException>(
            () => JsonSerializer.Deserialize<PlaylistSnapshotResponse>(json, MusicSyncJson.Options));
    }

    [Fact]
    public void PlaylistTrackDto_allows_missing_optional_album_and_duration()
    {
        const string json = """{"trackId":"4uLU6hMCjMI75M1A2tKUQC","title":"Utwór","artists":["Artysta"]}""";

        var track = JsonSerializer.Deserialize<PlaylistTrackDto>(json, MusicSyncJson.Options);

        Assert.NotNull(track);
        Assert.Equal("4uLU6hMCjMI75M1A2tKUQC", track.TrackId);
        Assert.Equal("Utwór", track.Title);
        Assert.Equal(["Artysta"], track.Artists);
        Assert.Null(track.Album);
        Assert.Null(track.DurationSeconds);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"title":"T","artists":["A"]}""")]
    [InlineData("""{"trackId":"1","artists":["A"]}""")]
    [InlineData("""{"trackId":"1","title":"T"}""")]
    [InlineData("""{"trackId":null,"title":"T","artists":["A"]}""")]
    [InlineData("""{"trackId":"1","title":null,"artists":["A"]}""")]
    [InlineData("""{"trackId":"1","title":"T","artists":null}""")]
    public void PlaylistTrackDto_rejects_missing_or_null_required_fields(string json)
    {
        Assert.Throws<JsonException>(
            () => JsonSerializer.Deserialize<PlaylistTrackDto>(json, MusicSyncJson.Options));
    }

    [Fact]
    public void TrackFileDto_round_trips_with_trackId_and_omits_when_null()
    {
        var withId = new TrackFileDto("Artist - Title.mp3", 1024, Sha256, "4uLU6hMCjMI75M1A2tKUQC");
        var jsonWithId = JsonSerializer.Serialize(withId, MusicSyncJson.Options);
        var expectedWithId =
            $$"""{"fileName":"Artist - Title.mp3","sizeBytes":1024,"sha256":"{{Sha256}}","trackId":"4uLU6hMCjMI75M1A2tKUQC"}""";

        Assert.Equal(expectedWithId, jsonWithId);
        Assert.Equal(withId, JsonSerializer.Deserialize<TrackFileDto>(jsonWithId, MusicSyncJson.Options));

        var withoutId = new TrackFileDto("Artist - Title.mp3", 1024, Sha256);
        var jsonWithoutId = JsonSerializer.Serialize(withoutId, MusicSyncJson.Options);
        Assert.DoesNotContain("trackId", jsonWithoutId, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TrackFileDto_deserializes_legacy_json_without_trackId_as_null(bool includeExplicitNull)
    {
        var json = includeExplicitNull
            ? $$"""{"fileName":"Old - Track.mp3","sizeBytes":2048,"sha256":"{{Sha256}}","trackId":null}"""
            : $$"""{"fileName":"Old - Track.mp3","sizeBytes":2048,"sha256":"{{Sha256}}"}""";

        var file = JsonSerializer.Deserialize<TrackFileDto>(json, MusicSyncJson.Options);

        Assert.NotNull(file);
        Assert.Equal("Old - Track.mp3", file.FileName);
        Assert.Equal(2048, file.SizeBytes);
        Assert.Equal(Sha256, file.Sha256);
        Assert.Null(file.TrackId);
    }

    [Fact]
    public void CreateJobRequest_round_trips_with_trackIds_and_omits_when_null()
    {
        var request = new CreateJobRequest(
            "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC",
            DownloadEngine.SpotDl,
            "mp3",
            null,
            ["4uLU6hMCjMI75M1A2tKUQC", "11dFghVXANMlKmJXsNCbNl"]);

        var json = JsonSerializer.Serialize(request, MusicSyncJson.Options);
        const string expectedJson =
            """{"url":"https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC","engine":"spotDl","audioFormat":"mp3","folderName":null,"trackIds":["4uLU6hMCjMI75M1A2tKUQC","11dFghVXANMlKmJXsNCbNl"]}""";

        Assert.Equal(expectedJson, json);
        var deserialized = JsonSerializer.Deserialize<CreateJobRequest>(json, MusicSyncJson.Options);
        Assert.NotNull(deserialized);
        Assert.Equal(["4uLU6hMCjMI75M1A2tKUQC", "11dFghVXANMlKmJXsNCbNl"], deserialized.TrackIds);

        var withoutTrackIds = new CreateJobRequest("https://open.spotify.com/playlist/1", DownloadEngine.SpotDl, "mp3", "Mix");
        Assert.DoesNotContain("trackIds", JsonSerializer.Serialize(withoutTrackIds, MusicSyncJson.Options), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"url":"https://open.spotify.com/playlist/1","engine":"spotDl","audioFormat":"mp3"}""")]
    [InlineData("""{"url":"https://open.spotify.com/playlist/1","engine":"spotDl","audioFormat":"mp3","folderName":"Rower"}""")]
    [InlineData("""{"url":"https://open.spotify.com/playlist/1","engine":"spotDl","audioFormat":"mp3","folderName":null,"trackIds":null}""")]
    public void CreateJobRequest_deserializes_legacy_json_without_trackIds_as_null(string json)
    {
        var request = JsonSerializer.Deserialize<CreateJobRequest>(json, MusicSyncJson.Options);

        Assert.NotNull(request);
        Assert.Null(request.TrackIds);
    }

    [Fact]
    public void JobStatusResponse_deserializes_mixed_legacy_and_trackId_files()
    {
        var json =
            $$"""{"jobId":"{{JobId.ToString("D", CultureInfo.InvariantCulture)}}","status":"completed","totalFiles":2,"readyFiles":2,"lastMessage":"OK","files":[{"fileName":"Old.mp3","sizeBytes":100,"sha256":"{{Sha256}}"},{"fileName":"New.mp3","sizeBytes":200,"sha256":"{{Sha256}}","trackId":"4uLU6hMCjMI75M1A2tKUQC"}]}""";

        var response = JsonSerializer.Deserialize<JobStatusResponse>(json, MusicSyncJson.Options);

        Assert.NotNull(response);
        Assert.Equal(2, response.Files.Count);
        Assert.Null(response.Files[0].TrackId);
        Assert.Equal("4uLU6hMCjMI75M1A2tKUQC", response.Files[1].TrackId);
    }
}
