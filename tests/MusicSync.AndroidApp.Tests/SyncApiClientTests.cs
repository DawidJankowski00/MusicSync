using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Tests.Localization;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Tests;

public sealed class SyncApiClientTests
{
    private const string BaseUrl = "http://100.64.0.10:5000";
    private const string ApiKey = "secret-api-key-123";

    [Fact]
    public async Task GetHealthAsync_calls_health_without_api_key_and_parses_HealthResponse()
    {
        var handler = new RecordingHttpMessageHandler(_ => JsonResponse(
            HttpStatusCode.OK,
            new HealthResponse("1.0.0", SpotDlAvailable: true, SpotifyDirectAvailable: false)));

        var client = CreateClient(handler);
        var health = await client.GetHealthAsync();

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("http://100.64.0.10:5000/api/health", request.Uri);
        Assert.False(request.Headers.ContainsKey(SyncApiClient.ApiKeyHeaderName));

        Assert.Equal("1.0.0", health.ServerVersion);
        Assert.True(health.SpotDlAvailable);
        Assert.False(health.SpotifyDirectAvailable);
    }

    [Fact]
    public async Task CreateJobAsync_sends_X_Api_Key_and_camelCase_body_and_returns_job_id()
    {
        var expectedJobId = Guid.NewGuid();
        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Accepted)
        {
            Content = new StringContent($$"""{"jobId":"{{expectedJobId:D}}"}""", Encoding.UTF8, "application/json")
        });

        var client = CreateClient(handler);
        var jobId = await client.CreateJobAsync(new CreateJobRequest(
            "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M",
            DownloadEngine.SpotDl,
            "mp3",
            "Road Trip"));

        Assert.Equal(expectedJobId, jobId);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://100.64.0.10:5000/api/jobs", request.Uri);
        Assert.Equal(ApiKey, request.Headers[SyncApiClient.ApiKeyHeaderName]);

        using var doc = JsonDocument.Parse(request.Body!);
        Assert.Equal("https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M", doc.RootElement.GetProperty("url").GetString());
        Assert.Equal("spotDl", doc.RootElement.GetProperty("engine").GetString());
        Assert.Equal("mp3", doc.RootElement.GetProperty("audioFormat").GetString());
        Assert.Equal("Road Trip", doc.RootElement.GetProperty("folderName").GetString());
    }

    [Fact]
    public async Task GetJobStatusAsync_sends_X_Api_Key_and_parses_JobStatusResponse()
    {
        var jobId = Guid.NewGuid();
        var expected = new JobStatusResponse(
            jobId,
            JobStatus.PartiallyCompleted,
            3,
            1,
            "Pobrano 1 z 3",
            [new TrackFileDto("Artist - Track.mp3", 12345L, new string('a', 64))]);

        var handler = new RecordingHttpMessageHandler(_ => JsonResponse(HttpStatusCode.OK, expected));

        var client = CreateClient(handler);
        var actual = await client.GetJobStatusAsync(jobId);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"http://100.64.0.10:5000/api/jobs/{jobId:D}", request.Uri);
        Assert.Equal(ApiKey, request.Headers[SyncApiClient.ApiKeyHeaderName]);

        Assert.Equal(expected.JobId, actual.JobId);
        Assert.Equal(JobStatus.PartiallyCompleted, actual.Status);
        Assert.Equal(3, actual.TotalFiles);
        Assert.Equal(1, actual.ReadyFiles);
        Assert.Equal("Pobrano 1 z 3", actual.LastMessage);
        Assert.Equal(expected.Files, actual.Files);
    }

    [Fact]
    public async Task DeleteJobAsync_sends_DELETE_with_X_Api_Key()
    {
        var jobId = Guid.NewGuid();
        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

        var client = CreateClient(handler);
        await client.DeleteJobAsync(jobId);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal($"http://100.64.0.10:5000/api/jobs/{jobId:D}", request.Uri);
        Assert.Equal(ApiKey, request.Headers[SyncApiClient.ApiKeyHeaderName]);
    }

    [Fact]
    public async Task UpdateToolsAsync_sends_POST_with_X_Api_Key_and_returns_body()
    {
        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Accepted)
        {
            Content = new StringContent("""{"state":"running"}""", Encoding.UTF8, "application/json")
        });

        var client = CreateClient(handler);
        var message = await client.UpdateToolsAsync();

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://100.64.0.10:5000/api/tools/update", request.Uri);
        Assert.Equal(ApiKey, request.Headers[SyncApiClient.ApiKeyHeaderName]);
        Assert.Equal("""{"state":"running"}""", message);
    }

    [Fact]
    public async Task GetToolsUpdateStatusAsync_sends_GET_with_X_Api_Key_and_returns_body()
    {
        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"state":"completed","succeeded":true}""", Encoding.UTF8, "application/json")
        });

        var client = CreateClient(handler);
        var status = await client.GetToolsUpdateStatusAsync();

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("http://100.64.0.10:5000/api/tools/update/status", request.Uri);
        Assert.Equal(ApiKey, request.Headers[SyncApiClient.ApiKeyHeaderName]);
        Assert.Equal("""{"state":"completed","succeeded":true}""", status);
    }

    [Fact]
    public async Task DownloadFileAsync_streams_file_escapes_filename_and_verifies_sha256()
    {
        var jobId = Guid.NewGuid();
        var fileBytes = Encoding.UTF8.GetBytes("full-mp3-audio-payload");
        var expectedSha = Convert.ToHexStringLower(SHA256.HashData(fileBytes));

        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(fileBytes)
        });

        var client = CreateClient(handler);
        using var destination = new MemoryStream();
        var reportedBytes = new List<long>();
        var progress = new SyncProgress(reportedBytes.Add);

        var actualSha = await client.DownloadFileAsync(
            jobId,
            "Artist #1 - Song & Title.mp3",
            destination,
            expectedSha,
            progress);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"http://100.64.0.10:5000/api/jobs/{jobId:D}/files/Artist%20%231%20-%20Song%20%26%20Title.mp3", request.Uri);
        Assert.Equal(ApiKey, request.Headers[SyncApiClient.ApiKeyHeaderName]);
        Assert.Null(request.RangeHeader);

        Assert.Equal(expectedSha, actualSha);
        Assert.Equal(fileBytes, destination.ToArray());
        Assert.Equal(fileBytes.LongLength, reportedBytes[^1]);
    }

    [Fact]
    public async Task DownloadFileAsync_resumes_from_offset_with_Range_header_and_verifies_full_file_sha256()
    {
        var jobId = Guid.NewGuid();
        var fullPayload = Encoding.UTF8.GetBytes("prefix-part-and-suffix-part");
        var splitAt = 11;
        var prefix = fullPayload[..splitAt];
        var suffix = fullPayload[splitAt..];
        var fullSha = Convert.ToHexStringLower(SHA256.HashData(fullPayload));

        var handler = new RecordingHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(suffix)
            };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(splitAt, fullPayload.Length - 1, fullPayload.Length);
            return response;
        });

        var client = CreateClient(handler);
        using var destination = new MemoryStream();
        await destination.WriteAsync(prefix);

        var actualSha = await client.DownloadFileAsync(jobId, "Track.mp3", destination, fullSha);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(ApiKey, request.Headers[SyncApiClient.ApiKeyHeaderName]);
        Assert.Equal($"bytes={splitAt}-", request.RangeHeader);

        Assert.Equal(fullSha, actualSha);
        Assert.Equal(fullPayload, destination.ToArray());
    }

    [Fact]
    public async Task DownloadFileAsync_resets_destination_when_server_returns_200_for_Range_request()
    {
        var jobId = Guid.NewGuid();
        var fullPayload = Encoding.UTF8.GetBytes("fresh-full-file-content");
        var fullSha = Convert.ToHexStringLower(SHA256.HashData(fullPayload));

        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(fullPayload)
        });

        var client = CreateClient(handler);
        using var destination = new MemoryStream();
        await destination.WriteAsync(Encoding.UTF8.GetBytes("stale-partial-bytes"));

        var actualSha = await client.DownloadFileAsync(jobId, "Track.mp3", destination, fullSha);

        Assert.Equal(fullSha, actualSha);
        Assert.Equal(fullPayload, destination.ToArray());
    }

    [Fact]
    public async Task DownloadFileAsync_throws_ChecksumMismatch_when_sha256_differs()
    {
        var jobId = Guid.NewGuid();
        var fileBytes = Encoding.UTF8.GetBytes("corrupted-payload");
        var actualHash = Convert.ToHexStringLower(SHA256.HashData(fileBytes));
        var wrongHash = new string(actualHash[0] == '0' ? '1' : '0', 64);

        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(fileBytes)
        });

        var client = CreateClient(handler);
        using var destination = new MemoryStream();

        var ex = await Assert.ThrowsAsync<SyncApiException>(() =>
            client.DownloadFileAsync(jobId, "Track.mp3", destination, wrongHash));

        Assert.Equal(SyncApiErrorKind.ChecksumMismatch, ex.Kind);
        Assert.Equal(wrongHash, ex.ExpectedSha256);
        Assert.Equal(actualHash, ex.ActualSha256);
    }

    [Fact]
    public async Task Errors_map_401_404_500_network_failure_and_invalid_url_to_SyncApiException()
    {
        var unconfigured = new SyncApiClient(new HttpClient(new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))));
        var badUrlEx = Assert.Throws<SyncApiException>(() => unconfigured.Configure("not-a-url", ApiKey));
        Assert.Equal(SyncApiErrorKind.InvalidConfiguration, badUrlEx.Kind);

        var unauthorizedClient = CreateClient(new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        var ex401 = await Assert.ThrowsAsync<SyncApiException>(() => unauthorizedClient.GetJobStatusAsync(Guid.NewGuid()));
        Assert.Equal(SyncApiErrorKind.Unauthorized, ex401.Kind);
        Assert.Equal(HttpStatusCode.Unauthorized, ex401.StatusCode);

        var notFoundClient = CreateClient(new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var ex404 = await Assert.ThrowsAsync<SyncApiException>(() => notFoundClient.GetJobStatusAsync(Guid.NewGuid()));
        Assert.Equal(SyncApiErrorKind.NotFound, ex404.Kind);
        Assert.Equal(HttpStatusCode.NotFound, ex404.StatusCode);

        var serverErrClient = CreateClient(new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent("boom")
        }));
        var ex500 = await Assert.ThrowsAsync<SyncApiException>(() => serverErrClient.UpdateToolsAsync());
        Assert.Equal(SyncApiErrorKind.ServerError, ex500.Kind);
        Assert.Equal(HttpStatusCode.InternalServerError, ex500.StatusCode);
        Assert.Contains("boom", ex500.Message);

        var networkClient = CreateClient(new RecordingHttpMessageHandler(_ => throw new HttpRequestException("Connection refused")));
        var netEx = await Assert.ThrowsAsync<SyncApiException>(() => networkClient.GetHealthAsync());
        Assert.Equal(SyncApiErrorKind.NetworkError, netEx.Kind);
    }

    [Fact]
    public async Task DownloadFileAsync_with_write_only_FileStream_prefix_downloads_from_zero_and_passes_sha256()
    {
        var jobId = Guid.NewGuid();
        var fullPayload = new byte[200_000];
        Random.Shared.NextBytes(fullPayload);
        var fullSha = Convert.ToHexStringLower(SHA256.HashData(fullPayload));
        const int prefixLength = 50_000;

        var tempDir = Path.Combine(Path.GetTempPath(), "musicsync-syncapi-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var partPath = Path.Combine(tempDir, "BigTrack.mp3.part");
            await File.WriteAllBytesAsync(partPath, fullPayload[..prefixLength]);

            var handler = new RecordingHttpMessageHandler(req =>
            {
                if (req.Headers.Range is not null)
                {
                    var resp = new HttpResponseMessage(HttpStatusCode.PartialContent)
                    {
                        Content = new ByteArrayContent(fullPayload[prefixLength..])
                    };
                    resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(prefixLength, fullPayload.Length - 1, fullPayload.Length);
                    return resp;
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(fullPayload)
                };
            });

            var client = CreateClient(handler);
            string actualSha;
            await using (var writeOnlyStream = new FileStream(partPath, FileMode.Open, FileAccess.Write))
            {
                actualSha = await client.DownloadFileAsync(jobId, "BigTrack.mp3", writeOnlyStream, fullSha);
            }

            var request = Assert.Single(handler.Requests);
            Assert.Null(request.RangeHeader);
            Assert.Equal(fullSha, actualSha);
            Assert.Equal(fullPayload, await File.ReadAllBytesAsync(partPath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DownloadFileAsync_retries_from_zero_when_server_returns_416_with_different_length()
    {
        var jobId = Guid.NewGuid();
        var fullPayload = Encoding.UTF8.GetBytes("20-byte-server-file!");
        var fullSha = Convert.ToHexStringLower(SHA256.HashData(fullPayload));
        var attempt = 0;

        var handler = new RecordingHttpMessageHandler(req =>
        {
            attempt++;
            if (attempt == 1)
            {
                Assert.Equal("bytes=50-", req.Headers.Range?.ToString());
                var resp416 = new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    Content = new ByteArrayContent([])
                };
                resp416.Content.Headers.ContentRange = new ContentRangeHeaderValue(fullPayload.Length);
                return resp416;
            }

            Assert.Null(req.Headers.Range);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(fullPayload)
            };
        });

        var client = CreateClient(handler);
        using var destination = new MemoryStream();
        await destination.WriteAsync(new byte[50]);

        var actualSha = await client.DownloadFileAsync(jobId, "Track.mp3", destination, fullSha);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("bytes=50-", handler.Requests[0].RangeHeader);
        Assert.Null(handler.Requests[1].RangeHeader);
        Assert.Equal(fullSha, actualSha);
        Assert.Equal(fullPayload, destination.ToArray());
    }

    [Fact]
    public async Task DownloadFileAsync_wraps_mid_stream_IOException_as_SyncApiException_NetworkError()
    {
        var jobId = Guid.NewGuid();
        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new MidStreamFailingStream(Encoding.UTF8.GetBytes("partial-10")))
        });

        var client = CreateClient(handler);
        using var destination = new MemoryStream();

        var ex = await Assert.ThrowsAsync<SyncApiException>(() =>
            client.DownloadFileAsync(jobId, "Track.mp3", destination));

        Assert.Equal(SyncApiErrorKind.NetworkError, ex.Kind);
        Assert.IsType<IOException>(ex.InnerException);
    }

    private sealed class MidStreamFailingStream(byte[] firstChunk) : Stream
    {
        private bool _sentFirst;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sentFirst)
            {
                _sentFirst = true;
                firstChunk.CopyTo(buffer);
                return ValueTask.FromResult(firstChunk.Length);
            }

            throw new IOException("Wi-Fi dropped");
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("en-US", "en")]
    [InlineData("pl-PL", "pl")]
    [InlineData("pl", "pl")]
    [InlineData("de-DE", "en")]
    public async Task Every_request_asks_the_server_for_texts_in_the_app_language(string uiCulture, string expected)
    {
        var handler = new RecordingHttpMessageHandler(_ => JsonResponse(
            HttpStatusCode.OK,
            new HealthResponse("1.0.0", SpotDlAvailable: true, SpotifyDirectAvailable: false)));
        var client = CreateClient(handler);

        using (new UiCultureScope(uiCulture))
        {
            await client.GetHealthAsync();
            await client.GetJobStatusAsync(Guid.NewGuid()).ContinueWith(_ => { }, TaskScheduler.Default);
        }

        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, r => Assert.Equal(expected, r.Headers["Accept-Language"]));
    }

    [Fact]
    public async Task Client_error_texts_follow_the_app_language()
    {
        var client = CreateClient(new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));

        var english = await Assert.ThrowsAsync<SyncApiException>(() => client.GetJobStatusAsync(Guid.NewGuid()));
        SyncApiException polish;
        using (new UiCultureScope("pl-PL"))
        {
            polish = await Assert.ThrowsAsync<SyncApiException>(() => client.GetJobStatusAsync(Guid.NewGuid()));
        }

        Assert.Equal("Access denied (401): wrong or missing X-Api-Key key.", english.Message);
        Assert.Equal("Odmowa dostępu (401): nieprawidłowy lub brakujący klucz X-Api-Key.", polish.Message);
    }

    private static SyncApiClient CreateClient(HttpMessageHandler handler) =>
        new(new HttpClient(handler), new SyncApiClientOptions
        {
            BaseUrl = BaseUrl,
            ApiKey = ApiKey
        });

    private static HttpResponseMessage JsonResponse<T>(HttpStatusCode statusCode, T payload) =>
        new(statusCode)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(payload, MusicSyncJson.Options),
                Encoding.UTF8,
                "application/json")
        };

    private sealed class SyncProgress(Action<long> onReport) : IProgress<long>
    {
        public void Report(long value) => onReport(value);
    }

    private sealed record RecordedRequest(
        HttpMethod Method,
        string Uri,
        Dictionary<string, string> Headers,
        string? RangeHeader,
        string? Body);

    private sealed class RecordingHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in request.Headers)
            {
                headers[header.Key] = string.Join(",", header.Value);
            }

            var body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri?.AbsoluteUri ?? string.Empty,
                headers,
                request.Headers.Range?.ToString(),
                body));

            return responder(request);
        }
    }
}
