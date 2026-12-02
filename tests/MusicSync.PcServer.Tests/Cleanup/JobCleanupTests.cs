using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.Cleanup;

/// <summary>Bezpiecznik sprzątający stare zadania; wszystko w folderze tymczasowym.</summary>
public sealed class JobCleanupTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    private readonly string _downloadsDir = Path.Combine(Path.GetTempPath(), "musicsync-cleanup-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _time = new(Start);
    private readonly ControlledProvider _provider = new();
    private ServiceProvider _services = null!;
    private JobQueueService _queue = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_downloadsDir);
        var services = new ServiceCollection();
        services.AddMusicSyncJobQueue(options => options.DownloadsDirectory = _downloadsDir);
        services.AddDownloadProvider(DownloadEngine.SpotDl, _provider);
        _services = services.BuildServiceProvider();
        _queue = _services.GetRequiredService<JobQueueService>();
        await _queue.StartAsync(CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        _provider.ReleaseAll();
        await _queue.StopAsync(CancellationToken.None);
        await _services.DisposeAsync();
        if (Directory.Exists(_downloadsDir))
        {
            Directory.Delete(_downloadsDir, recursive: true);
        }
    }

    [Fact]
    public async Task Finished_job_is_removed_with_its_files_only_after_the_max_age()
    {
        var jobId = await EnqueueFinishedJobAsync();
        var jobDir = _queue.GetJobWorkingDirectory(jobId)!;
        var cleanup = CreateCleanup(maxAgeHours: 24);

        Assert.Equal(0, cleanup.RunOnce());
        _time.Advance(TimeSpan.FromHours(23));
        Assert.Equal(0, cleanup.RunOnce());
        Assert.NotNull(_queue.GetJob(jobId));
        Assert.True(Directory.Exists(jobDir));

        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, cleanup.RunOnce());

        Assert.Null(_queue.GetJob(jobId));
        Assert.False(Directory.Exists(jobDir));
    }

    [Fact]
    public async Task Running_job_is_never_removed_however_old()
    {
        var jobId = await _queue.EnqueueAsync(Request());
        await _provider.WaitUntilStartedAsync();
        var cleanup = CreateCleanup(maxAgeHours: 1);

        cleanup.RunOnce();
        _time.Advance(TimeSpan.FromDays(3));
        Assert.Equal(0, cleanup.RunOnce());

        Assert.Equal(JobStatus.Running, _queue.GetJob(jobId)!.Status);
    }

    [Fact]
    public async Task Age_is_counted_from_when_the_job_finished_not_from_when_it_was_queued()
    {
        var jobId = await _queue.EnqueueAsync(Request());
        await _provider.WaitUntilStartedAsync();
        var cleanup = CreateCleanup(maxAgeHours: 2);

        cleanup.RunOnce();
        _time.Advance(TimeSpan.FromHours(5));
        cleanup.RunOnce();
        _provider.ReleaseAll();
        await WaitForTerminalAsync(jobId);

        cleanup.RunOnce();
        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, cleanup.RunOnce());
        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, cleanup.RunOnce());
    }

    [Fact]
    public void Orphaned_job_folder_from_a_previous_run_is_removed_when_old_and_other_folders_are_left_alone()
    {
        var oldOrphan = CreateDirectory(Guid.NewGuid().ToString("N"), Start - TimeSpan.FromHours(30));
        var freshOrphan = CreateDirectory(Guid.NewGuid().ToString("N"), Start - TimeSpan.FromHours(1));
        var notAJob = CreateDirectory("moje-pliki", Start - TimeSpan.FromDays(10));
        var cleanup = CreateCleanup(maxAgeHours: 24);

        Assert.Equal(1, cleanup.RunOnce());

        Assert.False(Directory.Exists(oldOrphan));
        Assert.True(Directory.Exists(freshOrphan));
        Assert.True(Directory.Exists(notAJob));
    }

    [Fact]
    public async Task Folder_of_a_known_job_is_not_treated_as_an_orphan()
    {
        var jobId = await EnqueueFinishedJobAsync();
        var jobDir = _queue.GetJobWorkingDirectory(jobId)!;
        Directory.SetLastWriteTimeUtc(jobDir, (Start - TimeSpan.FromDays(5)).UtcDateTime);
        var cleanup = CreateCleanup(maxAgeHours: 24);

        Assert.Equal(0, cleanup.RunOnce());

        Assert.True(Directory.Exists(jobDir));
        Assert.NotNull(_queue.GetJob(jobId));
    }

    [Fact]
    public void Options_are_read_from_the_JobCleanup_section_and_must_be_positive()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["JobCleanup:MaxAgeHours"] = "6",
                ["JobCleanup:IntervalMinutes"] = "15"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddJobCleanup(configuration);
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<JobCleanupOptions>();
        Assert.Equal(TimeSpan.FromHours(6), options.MaxAge);
        Assert.Equal(TimeSpan.FromMinutes(15), options.Interval);

        Assert.Throws<ArgumentException>(() => CreateCleanup(maxAgeHours: 0));
    }

    private JobCleanupService CreateCleanup(double maxAgeHours) => new(
        _queue,
        _services.GetRequiredService<JobStateStore>(),
        _services.GetRequiredService<JobQueueOptions>(),
        new JobCleanupOptions { MaxAgeHours = maxAgeHours, IntervalMinutes = 60 },
        _time);

    private async Task<Guid> EnqueueFinishedJobAsync()
    {
        _provider.ReleaseAll();
        var jobId = await _queue.EnqueueAsync(Request());
        await WaitForTerminalAsync(jobId);
        return jobId;
    }

    private async Task WaitForTerminalAsync(Guid jobId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (_queue.GetJob(jobId)?.Status is JobStatus.Queued or JobStatus.Running)
        {
            Assert.True(DateTime.UtcNow < deadline, "Zadanie nie zakończyło się w 5 s.");
            await Task.Delay(20);
        }
    }

    private string CreateDirectory(string name, DateTimeOffset lastWrite)
    {
        var path = Path.Combine(_downloadsDir, name);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "track.mp3"), "x");
        Directory.SetLastWriteTimeUtc(path, lastWrite.UtcDateTime);
        return path;
    }

    private static CreateJobRequest Request() =>
        new("https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC", DownloadEngine.SpotDl, "mp3");

    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>Silnik, który pisze jeden plik i czeka na zwolnienie (żeby zadanie mogło trwać).</summary>
    private sealed class ControlledProvider : IDownloadProvider
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public DownloadEngine Engine => DownloadEngine.SpotDl;

        public Task WaitUntilStartedAsync() => _started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        public void ReleaseAll() => _release.TrySetResult();

        public async Task<DownloadResult> DownloadAsync(
            string url,
            string outputDirectory,
            string audioFormat,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(outputDirectory);
            await File.WriteAllTextAsync(Path.Combine(outputDirectory, "A - 1.mp3"), "mp3", cancellationToken);
            _started.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            return new DownloadResult(DownloadOutcome.Completed, 1, "Pobrano 1 z 1 utworów.");
        }
    }
}
