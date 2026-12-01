using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.SpotifyDirect;

/// <summary>Testy <see cref="SpotifyDirectProvider"/> z fałszywym procesem CLI, zegarem oraz skryptem PowerShell.</summary>
public sealed class SpotifyDirectProviderTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(),
        "musicsync-spotifydirect-tests-" + Guid.NewGuid().ToString("N"));

    public SpotifyDirectProviderTests()
    {
        Directory.CreateDirectory(_tempDirectory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    [Fact]
    public void Engine_is_SpotifyDirect()
    {
        using var limiter = new RateLimiter();
        var provider = new SpotifyDirectProvider(new SpotifyDirectOptions(), new RecordingProcessRunner(), limiter);

        Assert.Equal(DownloadEngine.SpotifyDirect, provider.Engine);
    }

    [Fact]
    public async Task Unconfigured_provider_fails_without_invoking_process_or_waiting()
    {
        var clock = new FakeRateLimitClock();
        var runner = new RecordingProcessRunner();
        using var limiter = new RateLimiter(new RateLimitOptions(), clock, new SequenceRateLimitRandom(0.5));

        var provider = new SpotifyDirectProvider(
            new SpotifyDirectOptions { SearchPath = false },
            runner,
            limiter);

        var outputDir = Path.Combine(_tempDirectory, "unconfigured-out");
        var result = await provider.DownloadAsync(
            "https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT",
            outputDir,
            "mp3");

        Assert.Equal(DownloadOutcome.Failed, result.Outcome);
        Assert.Equal(0, result.TotalFiles);
        Assert.Empty(runner.Invocations);
        Assert.Empty(clock.RecordedDelays);
        Assert.False(Directory.Exists(outputDir));
    }

    [Fact]
    public void BuildArguments_expands_placeholders_and_preserves_zotify_output_template()
    {
        var options = CreateConfiguredOptions().Options;
        using var limiter = new RateLimiter();
        var provider = new SpotifyDirectProvider(options, new RecordingProcessRunner(), limiter);

        var outputDir = Path.Combine(_tempDirectory, "job-args");
        var args = provider.BuildArguments(
            "  https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M  ",
            outputDir,
            "MP3");

        Assert.Equal(
            [
                "--credentials-location", options.CredentialsPath,
                "--root-path", outputDir,
                "--output", "{artist} - {song_name}.{ext}",
                "--download-format", "mp3",
                "--bulk-wait-time", "3",
                "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M"
            ],
            args);
    }

    [Theory]
    [InlineData("", "mp3")]
    [InlineData("ftp://example.com/track", "mp3")]
    [InlineData("https://open.spotify.com/track/123\nrm -rf", "mp3")]
    [InlineData("https://open.spotify.com/track/123", "mp3;whoami")]
    [InlineData("https://open.spotify.com/track/123", "")]
    public void BuildArguments_rejects_invalid_url_and_audio_format(string url, string format)
    {
        using var limiter = new RateLimiter();
        var provider = new SpotifyDirectProvider(CreateConfiguredOptions().Options, new RecordingProcessRunner(), limiter);

        Assert.Throws<ArgumentException>(() => provider.BuildArguments(url, _tempDirectory, format));
    }

    [Fact]
    public async Task DownloadBatch_downloads_sequentially_one_track_at_a_time_with_delays_in_range_and_reports_progress()
    {
        var clock = new FakeRateLimitClock();
        var random = new SequenceRateLimitRandom(0.0, 1.0); // 3.0 s i 8.0 s
        using var limiter = new RateLimiter(new RateLimitOptions(), clock, random);

        var activeProcesses = 0;
        var maxConcurrentProcesses = 0;
        var runner = new RecordingProcessRunner
        {
            OnRunAsync = async (_, args, workingDir, _) =>
            {
                var active = Interlocked.Increment(ref activeProcesses);
                maxConcurrentProcesses = Math.Max(maxConcurrentProcesses, active);
                await Task.Delay(10);

                var index = args[^1][^1];
                await File.WriteAllTextAsync(Path.Combine(workingDir!, $"Artist - Track {index}.mp3"), "audio-bytes");

                Interlocked.Decrement(ref activeProcesses);
                return new ToolProcessOutput(0, $"Pobrano utwór {index}", string.Empty);
            }
        };

        var options = CreateConfiguredOptions().Options;
        var provider = new SpotifyDirectProvider(options, runner, limiter);
        var outputDir = Path.Combine(_tempDirectory, "batch-out");
        var reports = new List<DownloadProgress>();

        var result = await provider.DownloadBatchAsync(
            [
                "https://open.spotify.com/track/1",
                "https://open.spotify.com/track/2",
                "https://open.spotify.com/track/3"
            ],
            outputDir,
            "mp3",
            new SynchronousProgress(reports.Add));

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(3, result.TotalFiles);
        Assert.Equal(1, maxConcurrentProcesses);
        Assert.Equal(3, runner.Invocations.Count);
        Assert.Equal([TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(8)], clock.RecordedDelays);
        Assert.Equal(
            [
                new DownloadProgress(3, 1, "Pobrano utwór 1"),
                new DownloadProgress(3, 2, "Pobrano utwór 2"),
                new DownloadProgress(3, 3, "Pobrano utwór 3")
            ],
            reports);
    }

    [Fact]
    public async Task Concurrent_DownloadAsync_calls_execute_sequentially_with_rate_limit_delays()
    {
        var clock = new FakeRateLimitClock();
        var random = new SequenceRateLimitRandom(0.2, 0.8); // 4.0 s i 7.0 s
        using var limiter = new RateLimiter(new RateLimitOptions(), clock, random);

        var activeProcesses = 0;
        var maxConcurrentProcesses = 0;
        var trackCounter = 0;
        var runner = new RecordingProcessRunner
        {
            OnRunAsync = async (_, _, workingDir, _) =>
            {
                var active = Interlocked.Increment(ref activeProcesses);
                maxConcurrentProcesses = Math.Max(maxConcurrentProcesses, active);
                await Task.Delay(15);

                var number = Interlocked.Increment(ref trackCounter);
                await File.WriteAllTextAsync(Path.Combine(workingDir!, $"Track-{number}.mp3"), "data");

                Interlocked.Decrement(ref activeProcesses);
                return new ToolProcessOutput(0, $"Track {number} OK", string.Empty);
            }
        };

        var options = CreateConfiguredOptions().Options;
        var provider = new SpotifyDirectProvider(options, runner, limiter);
        var outputDir = Path.Combine(_tempDirectory, "concurrent-out");

        var jobs = Enumerable.Range(1, 3)
            .Select(i => Task.Run(() =>
                provider.DownloadAsync($"https://open.spotify.com/track/{i}", outputDir, "mp3")))
            .ToArray();

        var results = await Task.WhenAll(jobs);

        Assert.All(results, r => Assert.Equal(DownloadOutcome.Completed, r.Outcome));
        Assert.Equal(1, maxConcurrentProcesses);
        Assert.Equal([TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(7)], clock.RecordedDelays);
    }

    [Fact]
    public async Task DownloadBatch_returns_PartiallyCompleted_when_one_of_three_tracks_fails()
    {
        var clock = new FakeRateLimitClock();
        using var limiter = new RateLimiter(new RateLimitOptions(), clock, new SequenceRateLimitRandom(0.5));
        var callNumber = 0;

        var runner = new RecordingProcessRunner
        {
            OnRunAsync = async (_, _, workingDir, _) =>
            {
                var current = Interlocked.Increment(ref callNumber);
                if (current == 2)
                {
                    return new ToolProcessOutput(1, string.Empty, "Błąd audio key");
                }

                await File.WriteAllTextAsync(Path.Combine(workingDir!, $"Track-{current}.m4a"), "m4a-data");
                return new ToolProcessOutput(0, $"Pobrano {current}", string.Empty);
            }
        };

        var provider = new SpotifyDirectProvider(CreateConfiguredOptions().Options, runner, limiter);
        var outputDir = Path.Combine(_tempDirectory, "partial-out");

        var result = await provider.DownloadBatchAsync(
            [
                "https://open.spotify.com/track/1",
                "https://open.spotify.com/track/2",
                "https://open.spotify.com/track/3"
            ],
            outputDir,
            "m4a");

        Assert.Equal(DownloadOutcome.PartiallyCompleted, result.Outcome);
        Assert.Equal(2, result.TotalFiles);
        Assert.Equal(2, clock.RecordedDelays.Count);
    }

    [Fact]
    public async Task DownloadAsync_executes_real_fake_cli_script_with_custom_arguments_from_local_settings()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var scriptPath = Path.Combine(_tempDirectory, "fake-zotify.ps1");
        var credentialsPath = Path.Combine(_tempDirectory, "credentials.json");
        var outputDir = Path.Combine(_tempDirectory, "ps-out");

        await File.WriteAllTextAsync(credentialsPath, """{"username":"test","type":"AUTHENTICATION_STORED_SPOTIFY_CREDENTIALS"}""");
        await File.WriteAllTextAsync(
            scriptPath,
            """
            param(
                [string]$Credentials,
                [string]$OutputDir,
                [string]$Format,
                [string]$Url
            )
            if (-not (Test-Path $Credentials)) { exit 2 }
            New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
            Set-Content -Path (Join-Path $OutputDir "Fake Artist - Song.$Format") -Value "fake-audio-$Url"
            Write-Output "Downloaded $Url to $OutputDir"
            exit 0
            """);

        var options = new SpotifyDirectOptions
        {
            ExecutablePath = "powershell.exe",
            Arguments =
            [
                "-NoProfile",
                "-NonInteractive",
                "-ExecutionPolicy",
                "Bypass",
                "-File",
                scriptPath,
                "{credentialsPath}",
                "{outputDirectory}",
                "{audioFormat}",
                "{url}"
            ],
            CredentialsPath = credentialsPath,
            SearchPath = true
        };

        using var limiter = new RateLimiter(
            new RateLimitOptions { MinDelay = TimeSpan.Zero, MaxDelay = TimeSpan.Zero },
            new FakeRateLimitClock(),
            new SequenceRateLimitRandom(0.5));
        var provider = new SpotifyDirectProvider(options, new SystemToolProcessRunner(), limiter);

        var result = await provider.DownloadAsync(
            "https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT",
            outputDir,
            "mp3");

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(1, result.TotalFiles);
        Assert.Contains("Downloaded https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT", result.LastMessage);
        Assert.True(File.Exists(Path.Combine(outputDir, "Fake Artist - Song.mp3")));
    }

    private (SpotifyDirectOptions Options, string ExecutablePath, string CredentialsPath) CreateConfiguredOptions()
    {
        var exePath = Path.Combine(_tempDirectory, "fake-zotify.exe");
        var credentialsPath = Path.Combine(_tempDirectory, "credentials.json");
        File.WriteAllText(exePath, "fake-exe");
        File.WriteAllText(credentialsPath, """{"credentials":"ok"}""");

        var options = new SpotifyDirectOptions
        {
            ExecutablePath = exePath,
            CredentialsPath = credentialsPath,
            SearchPath = false
        };
        return (options, exePath, credentialsPath);
    }

    private sealed class RecordingProcessRunner : IToolProcessRunner
    {
        public List<(string FileName, IReadOnlyList<string> Arguments, string? WorkingDirectory)> Invocations { get; } = [];

        public Func<string, IReadOnlyList<string>, string?, CancellationToken, Task<ToolProcessOutput>>? OnRunAsync { get; init; }

        public Task<ToolProcessOutput> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory = null,
            CancellationToken cancellationToken = default)
        {
            lock (Invocations)
            {
                Invocations.Add((fileName, arguments, workingDirectory));
            }

            if (OnRunAsync is not null)
            {
                return OnRunAsync(fileName, arguments, workingDirectory, cancellationToken);
            }

            return Task.FromResult(new ToolProcessOutput(0, "OK", string.Empty));
        }
    }

    private sealed class SynchronousProgress(Action<DownloadProgress> callback) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => callback(value);
    }
}
