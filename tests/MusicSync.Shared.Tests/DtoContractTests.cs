using System.Globalization;
using System.Text.Json;

namespace MusicSync.Shared.Tests;

/// <summary>
/// Sprawdza dokładne nazwy pól camelCase i pełny round-trip JSON każdego typu kontraktu,
/// tak jak zobaczą go serwer PC i aplikacja mobilna.
/// </summary>
public sealed class DtoContractTests
{
    private const string Sha256 =
        "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

    private static readonly Guid JobId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    [Fact]
    public void CreateJobRequest_round_trips_with_camelCase_names()
    {
        var request = new CreateJobRequest(
            "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M",
            DownloadEngine.SpotifyDirect,
            "mp3",
            "Rower");

        const string expectedJson =
            """{"url":"https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M","engine":"spotifyDirect","audioFormat":"mp3","folderName":"Rower"}""";

        Assert.Equal(expectedJson, JsonSerializer.Serialize(request, MusicSyncJson.Options));
        Assert.Equal(request, RoundTrip(request));
    }

    [Fact]
    public void CreateJobRequest_allows_missing_folder_name()
    {
        const string json =
            """{"url":"https://open.spotify.com/album/1","engine":"spotDl","audioFormat":"mp3"}""";

        var request = JsonSerializer.Deserialize<CreateJobRequest>(json, MusicSyncJson.Options);

        Assert.NotNull(request);
        Assert.Equal(DownloadEngine.SpotDl, request.Engine);
        Assert.Null(request.FolderName);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"engine":"spotDl","audioFormat":"mp3"}""")]
    [InlineData("""{"url":"https://open.spotify.com/album/1","audioFormat":"mp3"}""")]
    [InlineData("""{"url":"https://open.spotify.com/album/1","engine":"spotDl"}""")]
    [InlineData("""{"url":null,"engine":"spotDl","audioFormat":"mp3"}""")]
    public void CreateJobRequest_rejects_missing_or_null_required_fields(string json)
    {
        // Wspólne opcje są ostre: brak url/engine/audioFormat lub null w polu nie-nullowalnym to JsonException,
        // a nie żądanie z pustymi polami i domyślnym silnikiem.
        Assert.Throws<JsonException>(
            () => JsonSerializer.Deserialize<CreateJobRequest>(json, MusicSyncJson.Options));
    }

    [Fact]
    public void JobStatusResponse_rejects_null_file_list()
    {
        var json =
            $$"""{"jobId":"{{JobId.ToString("D", CultureInfo.InvariantCulture)}}","status":"completed","totalFiles":0,"readyFiles":0,"lastMessage":"OK","files":null}""";

        Assert.Throws<JsonException>(
            () => JsonSerializer.Deserialize<JobStatusResponse>(json, MusicSyncJson.Options));
    }

    [Fact]
    public void CreateJobRequest_reads_PascalCase_names()
    {
        // Czytanie nie rozróżnia wielkości liter, więc starszy lub ręcznie pisany klient nadal zadziała.
        const string json =
            """{"Url":"https://open.spotify.com/album/1","Engine":"SpotDl","AudioFormat":"mp3","FolderName":null}""";

        var request = JsonSerializer.Deserialize<CreateJobRequest>(json, MusicSyncJson.Options);

        Assert.NotNull(request);
        Assert.Equal("https://open.spotify.com/album/1", request.Url);
        Assert.Equal(DownloadEngine.SpotDl, request.Engine);
        Assert.Null(request.FolderName);
    }

    [Fact]
    public void TrackFileDto_round_trips_with_camelCase_names()
    {
        var file = new TrackFileDto("Artist - Title.mp3", 5_242_880, Sha256);

        var expectedJson =
            $$"""{"fileName":"Artist - Title.mp3","sizeBytes":5242880,"sha256":"{{Sha256}}"}""";

        var json = JsonSerializer.Serialize(file, MusicSyncJson.Options);

        Assert.Equal(expectedJson, json);
        Assert.Equal(file, RoundTrip(file));
    }

    [Fact]
    public void JobStatusResponse_round_trips_with_files()
    {
        var response = new JobStatusResponse(
            JobId,
            JobStatus.PartiallyCompleted,
            3,
            2,
            "Gotowe 2 z 3 utworów",
            [new TrackFileDto("Artist - Title.mp3", 5_242_880, Sha256)]);

        var expectedJson =
            $$"""{"jobId":"{{JobId.ToString("D", CultureInfo.InvariantCulture)}}","status":"partiallyCompleted","totalFiles":3,"readyFiles":2,"lastMessage":"Gotowe 2 z 3 utwor\u00F3w","files":[{"fileName":"Artist - Title.mp3","sizeBytes":5242880,"sha256":"{{Sha256}}"}]}""";

        var json = JsonSerializer.Serialize(response, MusicSyncJson.Options);

        Assert.Equal(expectedJson, json);
        Assert.Equal(json, JsonSerializer.Serialize(RoundTrip(response), MusicSyncJson.Options));
    }

    [Fact]
    public void JobStatusResponse_accepts_empty_file_list()
    {
        var response = new JobStatusResponse(JobId, JobStatus.Queued, 3, 0, "W kolejce", []);

        var roundTripped = RoundTrip(response);

        Assert.Equal(JobStatus.Queued, roundTripped.Status);
        Assert.Empty(roundTripped.Files);
    }

    [Fact]
    public void JobStatusResponse_keeps_polish_last_message()
    {
        // System.Text.Json domyślnie eskape'uje znaki spoza ASCII (\u00F3, \u017C), ale wartość musi wrócić bez zmian.
        var response = new JobStatusResponse(JobId, JobStatus.Running, 3, 1, "Pobieranie: 1 z 3 utworów, żółć", []);

        Assert.Equal("Pobieranie: 1 z 3 utworów, żółć", RoundTrip(response).LastMessage);
    }

    [Fact]
    public void HealthResponse_round_trips_with_engine_availability()
    {
        var health = new HealthResponse("1.0.0", true, false);

        const string expectedJson =
            """{"serverVersion":"1.0.0","spotDlAvailable":true,"spotifyDirectAvailable":false}""";

        Assert.Equal(expectedJson, JsonSerializer.Serialize(health, MusicSyncJson.Options));
        Assert.Equal(health, RoundTrip(health));
    }

    private static T RoundTrip<T>(T value)
    {
        var json = JsonSerializer.Serialize(value, MusicSyncJson.Options);
        var result = JsonSerializer.Deserialize<T>(json, MusicSyncJson.Options);
        Assert.NotNull(result);
        return result;
    }
}
