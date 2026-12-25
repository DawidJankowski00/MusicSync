using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MusicSync.PcServer.Localization;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.Jobs;

/// <summary>A download that hangs is stopped after a time limit, so the next jobs run.</summary>
public sealed class JobLimitsTests : IDisposable
{
    private const string PlaylistUrl = "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M";

    // 600 ms without progress; the check runs every 20 ms.
    private const double ShortLimitMinutes = 0.01;

    private readonly string _downloads = Path.Combine(Path.GetTempPath(), "musicsync-limits-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_downloads))
        {
            Directory.Delete(_downloads, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_job_that_hangs_fails_after_the_limit_and_the_next_job_runs(bool engineReactsToStop)
    {
        var engine = new ScriptedEngine(async (call, folder, progress, ct) =>
        {
            if (call == 1)
            {
                await Task.Delay(Timeout.Infinite, engineReactsToStop ? ct : CancellationToken.None);
            }

            return await FinishOneTrackAsync(folder, progress);
        });
        await using var services = Build(engine, o => o.NoProgressMinutes = ShortLimitMinutes);
        var queue = await StartAsync(services);

        var hung = await queue.EnqueueAsync(new CreateJobRequest(PlaylistUrl, DownloadEngine.SpotDl, "mp3"));
        var next = await queue.EnqueueAsync(new CreateJobRequest(PlaylistUrl, DownloadEngine.SpotDl, "mp3"));

        var hungStatus = await WaitForEndAsync(queue, hung);
        Assert.Equal(JobStatus.Failed, hungStatus.Status);
        Assert.Contains("nothing happened for", hungStatus.LastMessage);
        Assert.Equal(JobStatus.Completed, (await WaitForEndAsync(queue, next)).Status);
    }

    [Theory]
    [InlineData("en", "The download was stopped because nothing happened")]
    [InlineData("pl", "Pobieranie zatrzymano, bo przez")]
    public async Task Finished_files_stay_and_the_file_in_progress_is_removed(string language, string expectedMessage)
    {
        var engine = new ScriptedEngine(async (_, folder, progress, ct) =>
        {
            await FinishOneTrackAsync(folder, progress, total: 5);
            await Task.Delay(50, ct);
            await File.WriteAllTextAsync(Path.Combine(folder, "B - Cut.mp3"), "half of a tr", ct);
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("Not reached.");
        });
        await using var services = Build(engine, o => o.NoProgressMinutes = ShortLimitMinutes);
        var queue = await StartAsync(services);

        Guid job;
        using (ServerCulture.Use(System.Globalization.CultureInfo.GetCultureInfo(language)))
        {
            job = await queue.EnqueueAsync(new CreateJobRequest(PlaylistUrl, DownloadEngine.SpotDl, "mp3"));
        }

        var status = await WaitForEndAsync(queue, job);
        Assert.Equal(JobStatus.PartiallyCompleted, status.Status);
        Assert.Equal("A - Done.mp3", Assert.Single(status.Files).FileName);
        Assert.Equal(5, status.TotalFiles);
        Assert.StartsWith(expectedMessage, status.LastMessage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cut_file_that_another_process_still_holds_is_never_delivered(bool releasedAfterAMoment)
    {
        FileStream? held = null;
        var engine = new ScriptedEngine(async (call, folder, progress, ct) =>
        {
            await FinishOneTrackAsync(folder, progress);
            await Task.Delay(50, ct);
            // Like FFmpeg: others may read the file, but not delete it.
            held = new FileStream(Path.Combine(folder, "B - Cut.mp3"), FileMode.Create, FileAccess.Write, FileShare.Read);
            await held.WriteAsync("half of a tr"u8.ToArray(), ct);
            await held.FlushAsync(ct);
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            finally
            {
                if (releasedAfterAMoment)
                {
                    _ = Task.Delay(700, CancellationToken.None).ContinueWith(_ => held.Dispose(), TaskScheduler.Default);
                }
            }

            throw new InvalidOperationException("Not reached.");
        });
        await using var services = Build(engine, o => o.NoProgressMinutes = ShortLimitMinutes);
        var queue = await StartAsync(services);
        try
        {
            var job = await queue.EnqueueAsync(new CreateJobRequest(PlaylistUrl, DownloadEngine.SpotDl, "mp3"));

            var status = await WaitForEndAsync(queue, job);
            Assert.Equal(JobStatus.PartiallyCompleted, status.Status);
            Assert.Equal("A - Done.mp3", Assert.Single(status.Files).FileName);
            // On Linux an open file can be deleted, so only Windows leaves it behind.
            Assert.Equal(
                OperatingSystem.IsWindows() && !releasedAfterAMoment,
                File.Exists(Path.Combine(queue.GetJobWorkingDirectory(job)!, "B - Cut.mp3")));
        }
        finally
        {
            held?.Dispose();
        }
    }

    [Fact]
    public async Task A_cancelled_process_is_gone_and_its_file_is_free_when_the_runner_returns()
    {
        Directory.CreateDirectory(_downloads);
        var (file, script) = OperatingSystem.IsWindows()
            ? ("powershell.exe", "$b = New-Object byte[] 300MB; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); $f = [IO.File]::Open('{0}', 'Create', 'Write', 'None'); [Console]::Out.WriteLine($PID); [Console]::Out.Flush(); Start-Sleep 120")
            : ("/bin/sh", "exec 3> '{0}'; echo $$; sleep 120");
        // Used memory makes the end of a killed process slow, so a runner that does not wait for it is caught.
        for (var number = 1; number <= 3; number++)
        {
            var held = Path.Combine(_downloads, $"held-{number}.mp3");
            using var cancel = new CancellationTokenSource();
            var started = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            string[] arguments = OperatingSystem.IsWindows()
                ? ["-NoProfile", "-Command", script.Replace("{0}", held)]
                : ["-c", script.Replace("{0}", held)];

            var run = new ProcessRunner().RunAsync(file, arguments, _downloads, line => started.TrySetResult(int.Parse(line)), cancel.Token);
            using var process = System.Diagnostics.Process.GetProcessById(await started.Task.WaitAsync(TimeSpan.FromSeconds(30)));
            _ = process.SafeHandle;
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

            Assert.True(process.WaitForExit(TimeSpan.Zero), "The process is still ending.");
            File.Delete(held);
            Assert.False(File.Exists(held));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_slow_job_with_progress_is_not_stopped(bool progressAsLines)
    {
        var started = DateTime.UtcNow;
        var engine = new ScriptedEngine(async (_, folder, progress, ct) =>
        {
            // About 2 s of work in small steps, over three times the limit.
            for (var step = 0; step < 20; step++)
            {
                await Task.Delay(100, ct);
                if (progressAsLines)
                {
                    progress?.Report(new DownloadProgress(1, 0, "same line"));
                }
                else
                {
                    await File.AppendAllTextAsync(Path.Combine(folder, "track.part"), "data", ct);
                }
            }

            return await FinishOneTrackAsync(folder, progress);
        });
        await using var services = Build(engine, o => o.NoProgressMinutes = ShortLimitMinutes);
        var queue = await StartAsync(services);

        var job = await queue.EnqueueAsync(new CreateJobRequest(PlaylistUrl, DownloadEngine.SpotDl, "mp3"));

        Assert.Equal(JobStatus.Completed, (await WaitForEndAsync(queue, job)).Status);
        Assert.True(DateTime.UtcNow - started > TimeSpan.FromMinutes(ShortLimitMinutes * 2));
    }

    [Fact]
    public async Task The_limit_of_the_whole_job_stops_a_job_that_still_reports()
    {
        var engine = new ScriptedEngine(async (_, _, progress, ct) =>
        {
            while (true)
            {
                await Task.Delay(20, ct);
                progress?.Report(new DownloadProgress(1, 0, "still working"));
            }
        });
        await using var services = Build(engine, o => o.MaxHours = 0.5 / 3600);
        var queue = await StartAsync(services);

        var job = await queue.EnqueueAsync(new CreateJobRequest(PlaylistUrl, DownloadEngine.SpotDl, "mp3"));

        var status = await WaitForEndAsync(queue, job);
        Assert.Equal(JobStatus.Failed, status.Status);
        Assert.Contains("took longer than", status.LastMessage);
    }

    [Fact]
    public async Task Zero_turns_the_limits_off()
    {
        var engine = new ScriptedEngine(async (_, folder, progress, ct) =>
        {
            await Task.Delay(1000, ct);
            return await FinishOneTrackAsync(folder, progress);
        });
        await using var services = Build(engine, o =>
        {
            o.NoProgressMinutes = 0;
            o.MaxHours = 0;
        });
        var queue = await StartAsync(services);

        var job = await queue.EnqueueAsync(new CreateJobRequest(PlaylistUrl, DownloadEngine.SpotDl, "mp3"));

        Assert.Equal(JobStatus.Completed, (await WaitForEndAsync(queue, job)).Status);
    }

    [Fact]
    public async Task The_limit_ends_the_real_process_of_the_engine()
    {
        var pidFile = Path.Combine(_downloads, "pid.txt");
        var runner = new ProcessRunner();
        var engine = new ScriptedEngine(async (_, folder, _, ct) =>
        {
            var (file, arguments) = OperatingSystem.IsWindows()
                ? ("powershell.exe", new[] { "-NoProfile", "-Command", $"Set-Content -LiteralPath '{pidFile}' $PID; Start-Sleep 120" })
                : ("/bin/sh", new[] { "-c", $"echo $$ > '{pidFile}'; sleep 120" });
            await runner.RunAsync(file, arguments, folder, cancellationToken: ct);
            return new DownloadResult(DownloadOutcome.Completed, 0, "ended by itself");
        });
        // 6 s, so that a slow start of PowerShell is not taken for a hung job before the process ID is written.
        await using var services = Build(engine, o => o.NoProgressMinutes = 0.1);
        var queue = await StartAsync(services);

        var job = await queue.EnqueueAsync(new CreateJobRequest(PlaylistUrl, DownloadEngine.SpotDl, "mp3"));

        Assert.Equal(JobStatus.Failed, (await WaitForEndAsync(queue, job)).Status);
        var pid = int.Parse(await File.ReadAllTextAsync(pidFile));
        Assert.DoesNotContain(System.Diagnostics.Process.GetProcesses(), p => p.Id == pid);
    }

    [Theory]
    [InlineData("NoProgressMinutes", 7, 24)]
    [InlineData("MaxHours", 30, 7)]
    public async Task The_server_reads_the_limits_from_the_configuration(string name, double noProgressMinutes, double maxHours)
    {
        await using var app = BuildServer(name, "7");
        var options = app.Services.GetRequiredService<JobQueueOptions>();

        Assert.Equal(noProgressMinutes, options.NoProgressMinutes);
        Assert.Equal(maxHours, options.MaxHours);
        Assert.StartsWith(_downloads, options.DownloadsDirectory);
    }

    [Fact]
    public async Task A_negative_limit_is_refused()
    {
        await using var app = BuildServer("NoProgressMinutes", "-1");

        Assert.Throws<ArgumentException>(() => app.Services.GetRequiredService<JobQueueService>());
    }

    /// <summary>The real server composition in temporary folders; it is never started, so no port is opened.</summary>
    private WebApplication BuildServer(string name, string value)
    {
        Directory.CreateDirectory(_downloads);
        return Program.BuildApp(
            [],
            new WebApplicationOptions { ContentRootPath = _downloads },
            builder => builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Server:ApiKey"] = "limits-test-key-1234",
                ["Server:WorkDirectory"] = Path.Combine(_downloads, "work"),
                ["Tools:SearchPath"] = "false",
                ["Tools:DownloadMissingOnStartup"] = "false",
                ["Tools:SpotDlStandaloneDownload"] = "false",
                ["Tools:AutoUpdate:Enabled"] = "false",
                ["Tools:ToolsDirectory"] = Path.Combine(_downloads, "tools"),
                [$"JobLimits:{name}"] = value
            }),
            userConfigDirectory: Path.Combine(_downloads, "config"),
            exeDirectory: _downloads,
            localAppDataDirectory: Path.Combine(_downloads, "local"),
            environment: _ => null);
    }

    private ServiceProvider Build(ScriptedEngine engine, Action<JobQueueOptions> configure)
    {
        var services = new ServiceCollection();
        services.AddMusicSyncJobQueue(options =>
        {
            options.DownloadsDirectory = _downloads;
            options.CheckInterval = TimeSpan.FromMilliseconds(20);
            options.StopGrace = TimeSpan.FromSeconds(1);
            configure(options);
        });
        services.AddDownloadProvider(DownloadEngine.SpotDl, engine);
        return services.BuildServiceProvider();
    }

    private static async Task<JobQueueService> StartAsync(ServiceProvider services)
    {
        var queue = services.GetRequiredService<JobQueueService>();
        await queue.StartAsync(CancellationToken.None);
        return queue;
    }

    private static async Task<DownloadResult> FinishOneTrackAsync(string folder, IProgress<DownloadProgress>? progress, int total = 1)
    {
        await File.WriteAllTextAsync(Path.Combine(folder, "A - Done.mp3"), "audio");
        await Task.Delay(20);
        progress?.Report(new DownloadProgress(total, 1, "Downloaded \"A - Done\""));
        return new DownloadResult(DownloadOutcome.Completed, total, "Done");
    }

    private static async Task<JobStatusResponse> WaitForEndAsync(JobQueueService queue, Guid job)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            if (queue.GetJob(job) is { Status: JobStatus.Completed or JobStatus.PartiallyCompleted or JobStatus.Failed } status)
            {
                return status;
            }

            await Task.Delay(15);
        }

        throw new TimeoutException($"Job {job} did not end; it is {queue.GetJob(job)?.Status}.");
    }

    private sealed class ScriptedEngine(
        Func<int, string, IProgress<DownloadProgress>?, CancellationToken, Task<DownloadResult>> script) : IDownloadProvider
    {
        private int _calls;

        public DownloadEngine Engine => DownloadEngine.SpotDl;

        public Task<DownloadResult> DownloadAsync(
            string url,
            string outputDirectory,
            string audioFormat,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            script(Interlocked.Increment(ref _calls), outputDirectory, progress, cancellationToken);
    }
}
