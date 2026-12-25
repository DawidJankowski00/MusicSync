using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MusicSync.PcServer.Localization;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;
using MusicSync.PcServer.Tests.Auth;
using MusicSync.PcServer.Tests.E2E;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.Tools;

/// <summary>Downloads and tool updates never run at the same time, and tools of the container image are left alone.</summary>
public sealed class ToolUseGateTests : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "musicsync-tool-gate-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _events = [];
    private readonly HeldRunner _tools;
    private readonly HeldEngine _engine;
    private readonly ServiceProvider _services;

    public ToolUseGateTests()
    {
        _tools = new HeldRunner(Log);
        _engine = new HeldEngine(Log);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMusicSyncJobQueue(options => options.DownloadsDirectory = _root);
        services.AddDownloadProvider(DownloadEngine.SpotDl, _engine);
        services.AddSingleton<ToolUseGate>();
        services.AddSingleton<IToolUpdateRunner>(_tools);
        services.AddSingleton<ToolUpdateService>();
        _services = services.BuildServiceProvider();
    }

    private JobQueueService Queue => _services.GetRequiredService<JobQueueService>();

    private ToolUpdateService Updates => _services.GetRequiredService<ToolUpdateService>();

    public async ValueTask DisposeAsync()
    {
        await Queue.StopAsync(CancellationToken.None);
        await Updates.StopAsync(CancellationToken.None);
        await _services.DisposeAsync();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task An_update_asked_for_during_a_download_says_that_it_waits_and_runs_before_the_next_job()
    {
        await StartAsync();
        var first = await EnqueueAsync();
        await _engine.Started.WaitAsync(Timeout);
        var second = await EnqueueAsync();

        Updates.StartOrGetCurrent();

        await WaitUntilAsync(() => Updates.GetStatus().WaitingForDownload == true);
        // Older phone apps know only idle, running and completed.
        Assert.Equal(ToolUpdateState.Running, Updates.GetStatus().State);
        Assert.Equal(["job starts"], Events());

        _engine.Finish();
        await _tools.Started.WaitAsync(Timeout);
        Assert.Null(Updates.GetStatus().WaitingForDownload);
        Assert.Equal(JobStatus.Completed, Queue.GetJob(first)!.Status);
        Assert.Equal(JobStatus.Queued, Queue.GetJob(second)!.Status);

        _tools.Finish();
        await _engine.Started.WaitAsync(Timeout);
        _engine.Finish();
        await WaitUntilAsync(() => Queue.GetJob(second)!.Status == JobStatus.Completed);
        Assert.Equal(["job starts", "job ends", "update starts", "update ends", "job starts", "job ends"], Events());
        Assert.True(Updates.GetStatus().Succeeded);
    }

    [Fact]
    public async Task A_job_created_during_an_update_starts_after_it()
    {
        await StartAsync();
        Updates.StartOrGetCurrent();
        await _tools.Started.WaitAsync(Timeout);
        Assert.Null(Updates.GetStatus().WaitingForDownload);

        var job = await EnqueueAsync();
        await Task.Delay(200);
        Assert.Equal(JobStatus.Queued, Queue.GetJob(job)!.Status);
        Assert.Equal(["update starts"], Events());

        _tools.Finish();
        await _engine.Started.WaitAsync(Timeout);
        Assert.Equal(["update starts", "update ends", "job starts"], Events());
        _engine.Finish();
    }

    [Fact]
    public async Task A_failed_update_lets_the_downloads_go_on()
    {
        _tools.Error = new InvalidOperationException("no disk space");
        await StartAsync();
        Updates.StartOrGetCurrent();
        await _tools.Started.WaitAsync(Timeout);
        var job = await EnqueueAsync();
        _tools.Finish();

        await _engine.Started.WaitAsync(Timeout);
        _engine.Finish();
        await WaitUntilAsync(() => Queue.GetJob(job)!.Status == JobStatus.Completed);
        Assert.False(Updates.GetStatus().Succeeded);
    }

    [Theory]
    [InlineData("en", "On this server yt-dlp, spotDL and FFmpeg are part of the container image or the system.")]
    [InlineData("pl", "Na tym serwerze yt-dlp, spotDL i FFmpeg są częścią obrazu kontenera albo systemu.")]
    public async Task In_the_container_the_request_runs_nothing_and_says_how_to_update(string language, string expected)
    {
        await using var factory = new MusicSyncServerFactory();
        await using var container = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IToolUpdateRunner>();
            services.AddSingleton<IToolUpdateRunner>(_tools);
            services.RemoveAll<ToolUpdatePolicy>();
            services.AddSingleton(ToolUpdatePolicy.Create(isWindows: false, new ToolAutoUpdateOptions { Enabled = false }));
        }));
        using var client = JobApi.CreateClient(container);
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd(language);

        using var response = await client.PostAsync("/api/tools/update", content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        // "completed" with an error text is what older phone apps can show.
        Assert.Equal("completed", json.RootElement.GetProperty("state").GetString());
        Assert.False(json.RootElement.GetProperty("succeeded").GetBoolean());
        Assert.True(json.RootElement.GetProperty("managedOutside").GetBoolean());
        Assert.StartsWith(expected, json.RootElement.GetProperty("errorMessage").GetString(), StringComparison.Ordinal);

        await Task.Delay(200);
        Assert.Empty(Events());
        using var status = JsonDocument.Parse(await client.GetStringAsync("/api/tools/update/status"));
        Assert.Equal("idle", status.RootElement.GetProperty("state").GetString());
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public void On_linux_the_server_updates_the_tools_only_when_the_owner_turned_that_on(bool isWindows, bool autoUpdate, bool expected) =>
        Assert.Equal(expected, ToolUpdatePolicy.Create(isWindows, new ToolAutoUpdateOptions { Enabled = autoUpdate }).CanUpdate);

    [Fact]
    public async Task The_real_server_shares_one_gate()
    {
        await using var factory = new MusicSyncServerFactory();
        using var client = JobApi.CreateClient(factory);
        using var held = await factory.Services.GetRequiredService<ToolUseGate>().EnterAsync(CancellationToken.None);

        var job = await JobApi.PostSpotDlJobAsync(client, "https://open.spotify.com/album/abc");
        await Task.Delay(300);

        Assert.Equal(JobStatus.Queued, factory.Services.GetRequiredService<JobQueueService>().GetJob(job)!.Status);
        factory.Services.GetRequiredService<ToolUpdateService>().TryStartAutomatic();
        await WaitUntilAsync(() => factory.Services.GetRequiredService<ToolUpdateService>().GetStatus().WaitingForDownload == true);
        factory.Services.GetRequiredService<JobQueueService>().DeleteJob(job);
    }

    private async Task StartAsync()
    {
        await Queue.StartAsync(CancellationToken.None);
        await Updates.StartAsync(CancellationToken.None);
    }

    private Task<Guid> EnqueueAsync() =>
        Queue.EnqueueAsync(new CreateJobRequest("https://open.spotify.com/album/abc", DownloadEngine.SpotDl, "mp3"));

    private void Log(string text)
    {
        lock (_events)
        {
            _events.Add(text);
        }
    }

    private List<string> Events()
    {
        lock (_events)
        {
            return [.. _events];
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The expected state did not come.");
            await Task.Delay(10);
        }
    }

    /// <summary>Work that starts, waits for the test, and ends.</summary>
    private sealed class Step
    {
        public SemaphoreSlim Started { get; } = new(0);

        public SemaphoreSlim Finished { get; } = new(0);

        public async Task RunAsync(Action<string> log, string name, CancellationToken cancellationToken)
        {
            log($"{name} starts");
            Started.Release();
            await Finished.WaitAsync(cancellationToken);
            log($"{name} ends");
        }
    }

    private sealed class HeldRunner(Action<string> log) : IToolUpdateRunner
    {
        private readonly Step _step = new();

        public SemaphoreSlim Started => _step.Started;

        public Exception? Error { get; set; }

        public void Finish() => _step.Finished.Release();

        public async Task<ToolUpdateReport> UpdateToolsAsync(CancellationToken cancellationToken = default)
        {
            await _step.RunAsync(log, "update", cancellationToken);
            return Error is null
                ? new ToolUpdateReport(new ToolCommandResult("yt-dlp", true, 0, "ok"), new ToolCommandResult("spotdl", true, 0, "ok"))
                : throw Error;
        }
    }

    private sealed class HeldEngine(Action<string> log) : IDownloadProvider
    {
        private readonly Step _step = new();

        public SemaphoreSlim Started => _step.Started;

        public DownloadEngine Engine => DownloadEngine.SpotDl;

        public void Finish() => _step.Finished.Release();

        public async Task<DownloadResult> DownloadAsync(
            string url,
            string outputDirectory,
            string audioFormat,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            await _step.RunAsync(log, "job", cancellationToken);
            return new DownloadResult(DownloadOutcome.Completed, 0, "done");
        }
    }
}
