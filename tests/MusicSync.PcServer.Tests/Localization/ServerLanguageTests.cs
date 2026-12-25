using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using MusicSync.PcServer.Localization;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;
using MusicSync.PcServer.Tests.Auth;
using MusicSync.PcServer.Tests.E2E;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.Localization;

/// <summary>
/// Texts the server sends to the phone follow the phone's <c>Accept-Language</c>: Polish for pl,
/// English for everything else, also when the work runs in the background after the request.
/// </summary>
public sealed class ServerLanguageTests : IAsyncLifetime
{
    private const string EnglishBadPlaylist = "The 'url' parameter must be a Spotify playlist address, e.g. https://open.spotify.com/playlist/<id>.";
    private const string PolishBadPlaylist = "Parametr 'url' musi być adresem playlisty Spotify, np. https://open.spotify.com/playlist/<id>.";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-language-tests-" + Guid.NewGuid().ToString("N"));

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_tempDir);
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }

        return Task.CompletedTask;
    }

    [Theory]
    [InlineData("en", EnglishBadPlaylist)]
    [InlineData("pl", PolishBadPlaylist)]
    [InlineData("pl-PL,pl;q=0.9,en;q=0.8", PolishBadPlaylist)]
    [InlineData("fr-FR, pl;q=0.5", PolishBadPlaylist)]
    [InlineData("de-DE", EnglishBadPlaylist)]
    [InlineData("en-US", EnglishBadPlaylist)]
    [InlineData(null, EnglishBadPlaylist)]
    public async Task The_same_endpoint_error_comes_in_the_phone_language_and_falls_back_to_english(string? acceptLanguage, string expected)
    {
        await using var factory = new MusicSyncServerFactory();
        using var client = JobApi.CreateClient(factory);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/playlists/snapshot?url=" + Uri.EscapeDataString("https://example.com/x"));
        if (acceptLanguage is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", acceptLanguage);
        }

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(expected, json.RootElement.GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("en", "The 'trackIds' list can have at most 200 tracks in one job.")]
    [InlineData("pl", "Lista 'trackIds' może zawierać maksymalnie 200 utworów w jednym zadaniu.")]
    public async Task Validation_errors_with_a_number_are_filled_in_the_phone_language(string acceptLanguage, string expected)
    {
        await using var factory = new MusicSyncServerFactory();
        using var client = JobApi.CreateClient(factory);
        var trackIds = Enumerable.Range(0, 201).Select(i => i.ToString("D22", System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/jobs")
        {
            Content = JsonContent.Create(
                new CreateJobRequest("https://open.spotify.com/playlist/abc", DownloadEngine.SpotDl, "mp3", TrackIds: [.. trackIds]),
                options: MusicSyncJson.Options),
        };
        request.Headers.TryAddWithoutValidation("Accept-Language", acceptLanguage);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(expected, json.RootElement.GetProperty("errors").GetProperty("trackIds")[0].GetString());
    }

    [Fact]
    public async Task A_job_reports_in_the_language_of_the_phone_that_created_it()
    {
        var services = new ServiceCollection();
        services.AddMusicSyncJobQueue(options => options.DownloadsDirectory = _tempDir);
        services.AddDownloadProvider(DownloadEngine.SpotDl, new WholePlaylistOnlyProvider());
        await using var sp = services.BuildServiceProvider();
        var queue = sp.GetRequiredService<JobQueueService>();
        var request = new CreateJobRequest(
            "https://open.spotify.com/playlist/abc", DownloadEngine.SpotDl, "mp3", TrackIds: ["4uLU6hMCjMI75M1A2tKUQC"]);

        Guid polishJob;
        using (ServerCulture.Use(ServerCulture.Polish))
        {
            polishJob = await queue.EnqueueAsync(request);
        }

        var englishJob = await queue.EnqueueAsync(request);

        // The queue runs on its own thread, whose language is the test default (English).
        await queue.StartAsync(CancellationToken.None);
        try
        {
            Assert.Equal(
                "Silnik pobierania 'SpotDl' nie obsługuje pobierania wybranych utworów (trackIds).",
                (await WaitForEndAsync(queue, polishJob)).LastMessage);
            Assert.Equal(
                "Download engine 'SpotDl' cannot download selected tracks (trackIds).",
                (await WaitForEndAsync(queue, englishJob)).LastMessage);
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData("en", "The job is in the queue.", "Starting download engine SpotDl...")]
    [InlineData("pl", "Zadanie czeka w kolejce.", "Uruchamianie silnika pobierania SpotDl...")]
    public async Task Waiting_and_starting_texts_of_a_job_are_in_the_phone_language(string language, string queued, string starting)
    {
        var engine = new SilentProvider();
        var services = new ServiceCollection();
        services.AddMusicSyncJobQueue(options => options.DownloadsDirectory = _tempDir);
        services.AddDownloadProvider(DownloadEngine.SpotDl, engine);
        await using var sp = services.BuildServiceProvider();
        var queue = sp.GetRequiredService<JobQueueService>();

        Guid job;
        using (ServerCulture.Use(System.Globalization.CultureInfo.GetCultureInfo(language)))
        {
            job = await queue.EnqueueAsync(new CreateJobRequest("https://open.spotify.com/album/abc", DownloadEngine.SpotDl, "mp3"));
        }

        Assert.Equal(queued, queue.GetJob(job)!.LastMessage);

        await queue.StartAsync(CancellationToken.None);
        try
        {
            await engine.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(starting, queue.GetJob(job)!.LastMessage);
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>An engine that has started and has not reported anything yet.</summary>
    private sealed class SilentProvider : IDownloadProvider
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public DownloadEngine Engine => DownloadEngine.SpotDl;

        public async Task<DownloadResult> DownloadAsync(
            string url,
            string outputDirectory,
            string audioFormat,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new DownloadResult(DownloadOutcome.Failed, 0, string.Empty);
        }
    }

    [Fact]
    public async Task A_manual_tools_update_reports_in_the_phone_language_and_an_automatic_one_in_english()
    {
        var runner = new FailingRunner();
        using var service = new ToolUpdateService(runner);
        await service.StartAsync(CancellationToken.None);
        try
        {
            using (ServerCulture.Use(ServerCulture.Polish))
            {
                service.StartOrGetCurrent();
            }

            Assert.Equal("yt-dlp: kod wyjścia 1", (await WaitForToolsAsync(service, runs: 1, runner)).ErrorMessage);

            using (ServerCulture.Use(ServerCulture.Polish))
            {
                Assert.True(service.TryStartAutomatic());
            }

            Assert.Equal("yt-dlp: exit code 1", (await WaitForToolsAsync(service, runs: 2, runner)).ErrorMessage);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("en-GB", "en")]
    [InlineData("pl", "pl")]
    [InlineData("pl-PL", "pl")]
    [InlineData("de-DE", "en")]
    [InlineData("", "en")]
    public void Select_maps_any_culture_to_a_supported_language(string culture, string expected)
    {
        Assert.Equal(expected, ServerCulture.Select(System.Globalization.CultureInfo.GetCultureInfo(culture)).Name);
    }

    private static async Task<JobStatusResponse> WaitForEndAsync(JobQueueService queue, Guid jobId)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (queue.GetJob(jobId) is { Status: JobStatus.Completed or JobStatus.PartiallyCompleted or JobStatus.Failed } status)
            {
                return status;
            }

            await Task.Delay(15);
        }

        throw new TimeoutException($"Job {jobId} did not end within 10 s.");
    }

    private static async Task<ToolUpdateStatus> WaitForToolsAsync(ToolUpdateService service, int runs, FailingRunner runner)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var status = service.GetStatus();
            if (runner.Runs >= runs && status.State == ToolUpdateState.Completed)
            {
                return status;
            }

            await Task.Delay(15);
        }

        throw new TimeoutException($"Tools update run {runs} did not end within 10 s.");
    }

    /// <summary>An engine without <see cref="ITrackSelectionDownloadProvider"/>: a job with trackIds fails with a message.</summary>
    private sealed class WholePlaylistOnlyProvider : IDownloadProvider
    {
        public DownloadEngine Engine => DownloadEngine.SpotDl;

        public Task<DownloadResult> DownloadAsync(
            string url,
            string outputDirectory,
            string audioFormat,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DownloadResult(DownloadOutcome.Completed, 0, "done"));
    }

    /// <summary>yt-dlp fails without an error text, so the server describes the exit code itself.</summary>
    private sealed class FailingRunner : IToolUpdateRunner
    {
        private int _runs;

        public int Runs => Volatile.Read(ref _runs);

        public Task<ToolUpdateReport> UpdateToolsAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _runs);
            return Task.FromResult(new ToolUpdateReport(
                new ToolCommandResult("yt-dlp", Succeeded: false, ExitCode: 1, Output: string.Empty),
                new ToolCommandResult("spotdl", Succeeded: true, ExitCode: 0, Output: string.Empty)));
        }
    }
}
