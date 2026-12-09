using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Endpoints;
using MusicSync.PcServer.Endpoints.Health;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.Endpoints;

public sealed class JobsAndToolsEndpointsTests : IAsyncLifetime
{
    private const string ApiKey = "endpoints-test-api-key";

    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "musicsync-endpoints-tests-" + Guid.NewGuid().ToString("N"));

    private string WorkDir => Path.Combine(_tempRoot, "downloads");
    private string ToolsDir => Path.Combine(_tempRoot, "tools");

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(WorkDir);
        Directory.CreateDirectory(ToolsDir);
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task PostJob_and_GetJob_returns_202_with_jobId_and_completes_with_files()
    {
        var payload = Encoding.UTF8.GetBytes("mp3-track-content-for-integration-test");
        var provider = new FakeDownloadProvider(DownloadEngine.SpotDl, async (_, outputDir, _, _, ct) =>
        {
            await File.WriteAllBytesAsync(Path.Combine(outputDir, "Artist - Song.mp3"), payload, ct);
            return new DownloadResult(DownloadOutcome.Completed, 1, "Pobrano 1 z 1.");
        });

        await using var factory = CreateFactory(provider: provider);
        using var client = CreateAuthorizedClient(factory);

        using var postResp = await client.PostAsJsonAsync(
            "/api/jobs",
            new CreateJobRequest("https://open.spotify.com/track/123", DownloadEngine.SpotDl, "mp3", "Road Trip"),
            MusicSyncJson.Options);

        Assert.Equal(HttpStatusCode.Accepted, postResp.StatusCode);

        using var postDoc = JsonDocument.Parse(await postResp.Content.ReadAsStringAsync());
        var jobId = postDoc.RootElement.GetProperty("jobId").GetGuid();
        Assert.NotEqual(Guid.Empty, jobId);
        Assert.Contains(jobId.ToString("D"), postResp.Headers.Location?.ToString(), StringComparison.OrdinalIgnoreCase);

        var status = await WaitForCompletedJobAsync(client, jobId);
        Assert.Equal(JobStatus.Completed, status.Status);
        Assert.Equal(1, status.TotalFiles);
        Assert.Equal(1, status.ReadyFiles);
        var file = Assert.Single(status.Files);
        Assert.Equal("Artist - Song.mp3", file.FileName);
        Assert.Equal(payload.LongLength, file.SizeBytes);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(payload)), file.Sha256);
    }

    [Fact]
    public async Task PostJob_rejects_invalid_url_and_unsupported_audio_format_with_400()
    {
        await using var factory = CreateFactory();
        using var client = CreateAuthorizedClient(factory);

        using var badUrlResp = await client.PostAsJsonAsync(
            "/api/jobs",
            new CreateJobRequest("ftp://invalid-url", DownloadEngine.SpotDl, "mp3"),
            MusicSyncJson.Options);
        Assert.Equal(HttpStatusCode.BadRequest, badUrlResp.StatusCode);

        using var badFormatResp = await client.PostAsJsonAsync(
            "/api/jobs",
            new CreateJobRequest("https://open.spotify.com/track/123", DownloadEngine.SpotDl, "exe"),
            MusicSyncJson.Options);
        Assert.Equal(HttpStatusCode.BadRequest, badFormatResp.StatusCode);
    }

    [Fact]
    public async Task Unknown_job_id_returns_404_for_get_file_and_delete()
    {
        await using var factory = CreateFactory();
        using var client = CreateAuthorizedClient(factory);
        var unknownId = Guid.NewGuid();

        using var getResp = await client.GetAsync($"/api/jobs/{unknownId:D}");
        Assert.Equal(HttpStatusCode.NotFound, getResp.StatusCode);

        using var fileResp = await client.GetAsync($"/api/jobs/{unknownId:D}/files/track.mp3");
        Assert.Equal(HttpStatusCode.NotFound, fileResp.StatusCode);

        using var delResp = await client.DeleteAsync($"/api/jobs/{unknownId:D}");
        Assert.Equal(HttpStatusCode.NotFound, delResp.StatusCode);
    }

    [Fact]
    public async Task GetJobFile_streams_full_file_and_supports_Range_206_PartialContent()
    {
        var payload = Enumerable.Range(0, 100).Select(i => (byte)i).ToArray();
        var provider = new FakeDownloadProvider(DownloadEngine.SpotDl, async (_, outputDir, _, _, ct) =>
        {
            await File.WriteAllBytesAsync(Path.Combine(outputDir, "Artist - Wait... What.mp3"), payload, ct);
            return new DownloadResult(DownloadOutcome.Completed, 1, "Gotowe");
        });

        await using var factory = CreateFactory(provider: provider);
        using var client = CreateAuthorizedClient(factory);

        var jobId = await CreateAndWaitJobAsync(client);
        var escapedName = Uri.EscapeDataString("Artist - Wait... What.mp3");

        using var fullResp = await client.GetAsync($"/api/jobs/{jobId:D}/files/{escapedName}");
        Assert.Equal(HttpStatusCode.OK, fullResp.StatusCode);
        Assert.Contains("bytes", fullResp.Headers.AcceptRanges);
        Assert.Equal("audio/mpeg", fullResp.Content.Headers.ContentType?.MediaType);
        Assert.Equal(payload, await fullResp.Content.ReadAsByteArrayAsync());

        using var rangeReq = new HttpRequestMessage(HttpMethod.Get, $"/api/jobs/{jobId:D}/files/{escapedName}");
        rangeReq.Headers.Range = new RangeHeaderValue(10, 29);
        using var rangeResp = await client.SendAsync(rangeReq);

        Assert.Equal(HttpStatusCode.PartialContent, rangeResp.StatusCode);
        Assert.Equal("bytes 10-29/100", rangeResp.Content.Headers.ContentRange?.ToString());
        Assert.Equal(payload[10..30], await rangeResp.Content.ReadAsByteArrayAsync());

        using var suffixReq = new HttpRequestMessage(HttpMethod.Get, $"/api/jobs/{jobId:D}/files/{escapedName}");
        suffixReq.Headers.Range = new RangeHeaderValue(10, null);
        using var suffixResp = await client.SendAsync(suffixReq);

        Assert.Equal(HttpStatusCode.PartialContent, suffixResp.StatusCode);
        Assert.Equal(payload[10..], await suffixResp.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task GetJobFile_rejects_path_traversal_attempts_with_400()
    {
        var secretOutsideWorkDir = Path.Combine(_tempRoot, "secret.txt");
        var secretInsideWorkDir = Path.Combine(WorkDir, "secret.txt");
        await File.WriteAllTextAsync(secretOutsideWorkDir, "top-secret-outside");
        await File.WriteAllTextAsync(secretInsideWorkDir, "top-secret-parent");

        var provider = new FakeDownloadProvider(DownloadEngine.SpotDl, async (_, outputDir, _, _, ct) =>
        {
            await File.WriteAllTextAsync(Path.Combine(outputDir, "Track.mp3"), "audio", ct);
            var subDir = Path.Combine(outputDir, "subdir");
            Directory.CreateDirectory(subDir);
            await File.WriteAllTextAsync(Path.Combine(subDir, "track.mp3"), "nested", ct);
            return new DownloadResult(DownloadOutcome.Completed, 1, "Gotowe");
        });

        await using var factory = CreateFactory(provider: provider);
        using var client = CreateAuthorizedClient(factory);
        var jobId = await CreateAndWaitJobAsync(client);

        foreach (var badPath in new[] { "..%5Csecret.txt", "subdir/track.mp3", "..%2Fsecret.txt", "..%2F..%2Fsecret.txt", "track.mp3%3Astream" })
        {
            using var resp = await client.GetAsync($"/api/jobs/{jobId:D}/files/{badPath}");
            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            var body = await resp.Content.ReadAsStringAsync();
            Assert.DoesNotContain("top-secret", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task DeleteJob_removes_working_directory_and_subsequent_GetJob_returns_404()
    {
        var provider = new FakeDownloadProvider(DownloadEngine.SpotDl, async (_, outputDir, _, _, ct) =>
        {
            await File.WriteAllTextAsync(Path.Combine(outputDir, "Track.mp3"), "audio", ct);
            return new DownloadResult(DownloadOutcome.Completed, 1, "Gotowe");
        });

        await using var factory = CreateFactory(provider: provider);
        using var client = CreateAuthorizedClient(factory);
        var jobId = await CreateAndWaitJobAsync(client);

        var jobDir = Path.Combine(WorkDir, jobId.ToString("N"));
        Assert.True(Directory.Exists(jobDir));

        using var deleteResp = await client.DeleteAsync($"/api/jobs/{jobId:D}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResp.StatusCode);
        Assert.False(Directory.Exists(jobDir));

        using var afterGet = await client.GetAsync($"/api/jobs/{jobId:D}");
        Assert.Equal(HttpStatusCode.NotFound, afterGet.StatusCode);
    }

    [Fact]
    public async Task PostToolsUpdate_requires_api_key_and_invokes_ToolBootstrapper()
    {
        var runner = new FakeToolProcessRunner();
        await using var factory = CreateFactory(runner: runner);

        using var anonClient = factory.CreateClient();
        using var unauthResp = await anonClient.PostAsync("/api/tools/update", content: null);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthResp.StatusCode);

        using var authClient = CreateAuthorizedClient(factory);
        using var authResp = await authClient.PostAsync("/api/tools/update", content: null);
        Assert.Equal(HttpStatusCode.Accepted, authResp.StatusCode);
        Assert.Equal("/api/tools/update/status", authResp.Headers.Location?.OriginalString);

        using var postDoc = JsonDocument.Parse(await authResp.Content.ReadAsStringAsync());
        Assert.Equal("running", postDoc.RootElement.GetProperty("state").GetString());

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        JsonDocument? completedDoc = null;
        while (DateTime.UtcNow < deadline)
        {
            using var statusResp = await authClient.GetAsync("/api/tools/update/status");
            Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
            var candidate = JsonDocument.Parse(await statusResp.Content.ReadAsStringAsync());
            if (candidate.RootElement.GetProperty("state").GetString() == "completed")
            {
                completedDoc = candidate;
                break;
            }

            candidate.Dispose();
            await Task.Delay(20);
        }

        Assert.NotNull(completedDoc);
        using (completedDoc)
        {
            Assert.True(completedDoc.RootElement.GetProperty("succeeded").GetBoolean());
            Assert.True(completedDoc.RootElement.GetProperty("ytDlp").GetProperty("succeeded").GetBoolean());
            Assert.True(completedDoc.RootElement.GetProperty("spotDl").GetProperty("succeeded").GetBoolean());
        }

        Assert.Contains(runner.Invocations, call => call.Arguments.SequenceEqual(["-U"]));
        Assert.Contains(runner.Invocations, call => call.Arguments.SequenceEqual(["install", "-U", "spotdl"]));
    }

    [Fact]
    public void JobsPathGuard_allows_legitimate_filenames_with_dots_and_blocks_traversal()
    {
        var jobDir = Path.Combine(WorkDir, "job-guard-test");

        Assert.True(JobsPathGuard.TryResolveSafeFilePath(jobDir, "Artist - Wait... What.mp3", out var safePath));
        Assert.Equal(Path.Combine(jobDir, "Artist - Wait... What.mp3"), safePath);

        Assert.False(JobsPathGuard.TryResolveSafeFilePath(jobDir, "..", out _));
        Assert.False(JobsPathGuard.TryResolveSafeFilePath(jobDir, ".", out _));
        Assert.False(JobsPathGuard.TryResolveSafeFilePath(jobDir, "../secret.txt", out _));
        Assert.False(JobsPathGuard.TryResolveSafeFilePath(jobDir, @"..\secret.txt", out _));
        Assert.False(JobsPathGuard.TryResolveSafeFilePath(jobDir, "sub/track.mp3", out _));
        Assert.False(JobsPathGuard.TryResolveSafeFilePath(jobDir, "track.mp3:stream", out _));
    }

    private EndpointsServerFactory CreateFactory(
        FakeDownloadProvider? provider = null,
        FakeToolProcessRunner? runner = null) =>
        new(
            ApiKey,
            WorkDir,
            ToolsDir,
            provider ?? new FakeDownloadProvider(DownloadEngine.SpotDl, (_, _, _, _, _) =>
                Task.FromResult(new DownloadResult(DownloadOutcome.Completed, 0, "ok"))),
            runner ?? new FakeToolProcessRunner());

    private static HttpClient CreateAuthorizedClient(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(ApiKeyMiddleware.HeaderName, ApiKey);
        return client;
    }

    private static async Task<Guid> CreateAndWaitJobAsync(HttpClient client)
    {
        using var postResp = await client.PostAsJsonAsync(
            "/api/jobs",
            new CreateJobRequest("https://open.spotify.com/track/abc", DownloadEngine.SpotDl, "mp3"),
            MusicSyncJson.Options);
        postResp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await postResp.Content.ReadAsStringAsync());
        var jobId = doc.RootElement.GetProperty("jobId").GetGuid();
        await WaitForCompletedJobAsync(client, jobId);
        return jobId;
    }

    private static async Task<JobStatusResponse> WaitForCompletedJobAsync(HttpClient client, Guid jobId)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var status = await client.GetFromJsonAsync<JobStatusResponse>($"/api/jobs/{jobId:D}", MusicSyncJson.Options);
            if (status is not null && status.Status is JobStatus.Completed or JobStatus.PartiallyCompleted or JobStatus.Failed)
            {
                return status;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException($"Job {jobId} did not finish within 5s.");
    }

    private sealed class EndpointsServerFactory(
        string apiKey,
        string workDir,
        string toolsDir,
        IDownloadProvider spotDlProvider,
        IToolProcessRunner processRunner)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Server:ApiKey"] = apiKey,
                    ["Server:WorkDirectory"] = workDir,
                    ["Tools:SearchPath"] = "false",
                    ["Tools:DownloadMissingOnStartup"] = "false",
                    ["Tools:SpotDlStandaloneDownload"] = "false",
                    ["Tools:ToolsDirectory"] = toolsDir
                }));

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IEngineAvailabilityProbe>();
                services.AddSingleton<IEngineAvailabilityProbe>(new FixedEngineProbe());

                services.RemoveAll<IToolProcessRunner>();
                services.AddSingleton(processRunner);

                services.AddDownloadProvider(DownloadEngine.SpotDl, spotDlProvider);
            });
        }
    }

    private sealed class FixedEngineProbe : IEngineAvailabilityProbe
    {
        public Task<EngineAvailability> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new EngineAvailability(SpotDl: true, SpotifyDirect: false));
    }

    private sealed class FakeDownloadProvider(
        DownloadEngine engine,
        Func<string, string, string, IProgress<DownloadProgress>?, CancellationToken, Task<DownloadResult>> handler)
        : IDownloadProvider
    {
        public DownloadEngine Engine { get; } = engine;

        public Task<DownloadResult> DownloadAsync(
            string url,
            string outputDirectory,
            string audioFormat,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            handler(url, outputDirectory, audioFormat, progress, cancellationToken);
    }

    private sealed class FakeToolProcessRunner : IToolProcessRunner
    {
        public List<(string FileName, IReadOnlyList<string> Arguments)> Invocations { get; } = [];

        public Task<ToolProcessOutput> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory = null,
            CancellationToken cancellationToken = default)
        {
            Invocations.Add((fileName, arguments));
            return Task.FromResult(new ToolProcessOutput(0, "updated", string.Empty));
        }
    }
}
