using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.SpotifyDirect;

/// <summary>
/// Testy <see cref="SpotifyDirectProvider"/> oraz <see cref="SpotifyEmbedTrackListResolver"/>
/// na ścieżce produkcyjnej <see cref="IDownloadProvider.DownloadAsync"/> (w tym przez <see cref="JobQueueService"/>).
/// </summary>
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
        var provider = new SpotifyDirectProvider(new SpotifyDirectOptions(), new RecordingStreamingProcessRunner(), limiter);

        Assert.Equal(DownloadEngine.SpotifyDirect, provider.Engine);
    }

    [Fact]
    public async Task Unconfigured_provider_fails_without_invoking_process_or_waiting()
    {
        var clock = new FakeRateLimitClock();
        var runner = new RecordingStreamingProcessRunner();
        using var limiter = new RateLimiter(new RateLimitOptions(), clock, new SequenceRateLimitRandom(0.5));
        var fakeHttp = new StubHttpMessageHandler(_ => throw new InvalidOperationException("HTTP nie powinien zostać wywołany."));
        using var httpClient = new HttpClient(fakeHttp);

        var provider = new SpotifyDirectProvider(
            new SpotifyDirectOptions { SearchPath = false },
            runner,
            limiter,
            new SpotifyEmbedTrackListResolver(httpClient));

        var outputDir = Path.Combine(_tempDirectory, "unconfigured-out");
        var result = await provider.DownloadAsync(
            "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M",
            outputDir,
            "mp3");

        Assert.Equal(DownloadOutcome.Failed, result.Outcome);
        Assert.Equal(0, result.TotalFiles);
        Assert.Empty(runner.Invocations);
        Assert.Empty(clock.RecordedDelays);
        Assert.Equal(0, fakeHttp.CallCount);
        Assert.False(Directory.Exists(outputDir));
    }

    [Fact]
    public void BuildArguments_expands_placeholders_and_preserves_zotify_output_template()
    {
        var options = CreateConfiguredOptions().Options;
        using var limiter = new RateLimiter();
        var provider = new SpotifyDirectProvider(options, new RecordingStreamingProcessRunner(), limiter);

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
        var provider = new SpotifyDirectProvider(
            CreateConfiguredOptions().Options,
            new RecordingStreamingProcessRunner(),
            limiter);

        Assert.Throws<ArgumentException>(() => provider.BuildArguments(url, _tempDirectory, format));
    }

    [Fact]
    public async Task DownloadAsync_for_playlist_resolves_tracks_and_downloads_sequentially_with_delays_in_range_and_streaming_progress()
    {
        var clock = new FakeRateLimitClock();
        var random = new SequenceRateLimitRandom(0.0, 1.0); // 3.0 s i 8.0 s
        using var limiter = new RateLimiter(new RateLimitOptions(), clock, random);

        var trackIds = new[] { "1111111111111111111111", "2222222222222222222222", "3333333333333333333333" };
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ => BuildEmbedHtmlResponse(trackIds)));
        var resolver = new SpotifyEmbedTrackListResolver(httpClient);

        var activeProcesses = 0;
        var maxConcurrentProcesses = 0;
        var trackIndex = 0;
        var runner = new RecordingStreamingProcessRunner
        {
            OnRunAsync = async (_, _, workingDir, onOutputLine, _) =>
            {
                var active = Interlocked.Increment(ref activeProcesses);
                maxConcurrentProcesses = Math.Max(maxConcurrentProcesses, active);
                var current = Interlocked.Increment(ref trackIndex);

                onOutputLine?.Invoke($"Start utworu {current}");
                await Task.Delay(10);
                await File.WriteAllTextAsync(Path.Combine(workingDir!, $"Artist - Track {current}.mp3"), "audio-bytes");
                onOutputLine?.Invoke($"Pobrano utwór {current}");

                Interlocked.Decrement(ref activeProcesses);
                return new ProcessRunResult(0, $"Pobrano utwór {current}", null);
            }
        };

        var options = CreateConfiguredOptions().Options;
        var provider = new SpotifyDirectProvider(options, runner, limiter, resolver);
        var outputDir = Path.Combine(_tempDirectory, "playlist-downloadasync-out");
        var reports = new List<DownloadProgress>();

        var result = await provider.DownloadAsync(
            "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M",
            outputDir,
            "mp3",
            new SynchronousProgress(reports.Add));

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(3, result.TotalFiles);
        Assert.Equal(1, maxConcurrentProcesses);
        Assert.Equal(3, runner.Invocations.Count);
        Assert.Equal(
            trackIds.Select(id => $"https://open.spotify.com/track/{id}").ToArray(),
            runner.Invocations.Select(inv => inv.Arguments[^1]).ToArray());
        Assert.Equal([TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(8)], clock.RecordedDelays);
        Assert.Contains(reports, r => r.LastMessage == "Start utworu 1" && r.TotalFiles == 3);
        Assert.Contains(reports, r => r.LastMessage == "Pobrano utwór 3" && r.ReadyFiles == 3 && r.TotalFiles == 3);
    }

    [Fact]
    public async Task DownloadAsync_for_playlist_through_JobQueueService_completes_with_scanned_files_and_rate_limit_delays()
    {
        var clock = new FakeRateLimitClock();
        var random = new SequenceRateLimitRandom(0.0, 1.0); // 3.0 s i 8.0 s
        var configured = CreateConfiguredOptions().Options;
        var downloadsRoot = Path.Combine(_tempDirectory, "queued-downloads");

        var trackIds = new[] { "aaaaaaaaaaaaaaaaaaaaaa", "bbbbbbbbbbbbbbbbbbbbbb", "cccccccccccccccccccccc" };
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ => BuildEmbedHtmlResponse(trackIds)));

        var activeProcesses = 0;
        var maxConcurrentProcesses = 0;
        var counter = 0;
        var runner = new RecordingStreamingProcessRunner
        {
            OnRunAsync = async (_, _, workingDir, onOutputLine, _) =>
            {
                var active = Interlocked.Increment(ref activeProcesses);
                maxConcurrentProcesses = Math.Max(maxConcurrentProcesses, active);
                var current = Interlocked.Increment(ref counter);

                await Task.Delay(10);
                await File.WriteAllTextAsync(Path.Combine(workingDir!, $"Artist - Queue Track {current}.mp3"), $"audio-{current}");
                onOutputLine?.Invoke($"Zotify OK {current}");

                Interlocked.Decrement(ref activeProcesses);
                return new ProcessRunResult(0, $"Zotify OK {current}", null);
            }
        };

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SpotifyDirect:ExecutablePath"] = configured.ExecutablePath,
                ["SpotifyDirect:CredentialsPath"] = configured.CredentialsPath,
                ["SpotifyDirect:SearchPath"] = "false",
                ["SpotifyDirect:MinDelaySeconds"] = "3",
                ["SpotifyDirect:MaxDelaySeconds"] = "8"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMusicSyncJobQueue(options => options.DownloadsDirectory = downloadsRoot);
        services.AddSpotifyDirect(configuration);
        services.Replace(ServiceDescriptor.Singleton<IRateLimitClock>(clock));
        services.Replace(ServiceDescriptor.Singleton<IRateLimitRandom>(random));
        services.Replace(ServiceDescriptor.Singleton<IStreamingProcessRunner>(runner));
        services.Replace(ServiceDescriptor.Singleton<ISpotifyTrackListResolver>(
            new SpotifyEmbedTrackListResolver(httpClient)));

        await using var provider = services.BuildServiceProvider();
        var queue = provider.GetRequiredService<JobQueueService>();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await queue.StartAsync(cts.Token);
        try
        {
            var jobId = await queue.EnqueueAsync(
                new CreateJobRequest(
                    "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M",
                    DownloadEngine.SpotifyDirect,
                    "mp3"),
                cts.Token);

            JobStatusResponse? finalStatus = null;
            while (!cts.IsCancellationRequested)
            {
                var status = queue.GetJob(jobId);
                if (status is not null
                    && status.Status is JobStatus.Completed or JobStatus.PartiallyCompleted or JobStatus.Failed)
                {
                    finalStatus = status;
                    break;
                }

                await Task.Delay(20, cts.Token);
            }

            Assert.NotNull(finalStatus);
            Assert.Equal(JobStatus.Completed, finalStatus.Status);
            Assert.Equal(3, finalStatus.TotalFiles);
            Assert.Equal(3, finalStatus.ReadyFiles);
            Assert.Equal(3, finalStatus.Files.Count);
            Assert.All(finalStatus.Files, file => Assert.False(string.IsNullOrWhiteSpace(file.Sha256)));
            Assert.Equal(1, maxConcurrentProcesses);
            Assert.Equal(3, runner.Invocations.Count);
            Assert.Equal([TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(8)], clock.RecordedDelays);
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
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
        var runner = new RecordingStreamingProcessRunner
        {
            OnRunAsync = async (_, _, workingDir, onOutputLine, _) =>
            {
                var active = Interlocked.Increment(ref activeProcesses);
                maxConcurrentProcesses = Math.Max(maxConcurrentProcesses, active);
                await Task.Delay(15);

                var number = Interlocked.Increment(ref trackCounter);
                await File.WriteAllTextAsync(Path.Combine(workingDir!, $"Track-{number}.mp3"), "data");
                onOutputLine?.Invoke($"Track {number} OK");

                Interlocked.Decrement(ref activeProcesses);
                return new ProcessRunResult(0, $"Track {number} OK", null);
            }
        };

        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ => throw new InvalidOperationException("Brak HTTP dla pojedynczego utworu.")));
        var options = CreateConfiguredOptions().Options;
        var provider = new SpotifyDirectProvider(
            options,
            runner,
            limiter,
            new SpotifyEmbedTrackListResolver(httpClient));
        var outputDir = Path.Combine(_tempDirectory, "concurrent-out");

        var jobs = Enumerable.Range(1, 3)
            .Select(i => Task.Run(() =>
                provider.DownloadAsync($"https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPW0{i}", outputDir, "mp3")))
            .ToArray();

        var results = await Task.WhenAll(jobs);

        Assert.All(results, r => Assert.Equal(DownloadOutcome.Completed, r.Outcome));
        Assert.Equal(1, maxConcurrentProcesses);
        Assert.Equal([TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(7)], clock.RecordedDelays);
    }

    [Fact]
    public async Task DownloadAsync_for_playlist_returns_PartiallyCompleted_when_one_of_three_tracks_fails()
    {
        var clock = new FakeRateLimitClock();
        using var limiter = new RateLimiter(new RateLimitOptions(), clock, new SequenceRateLimitRandom(0.5));
        var trackIds = new[] { "111111111111111111111a", "222222222222222222222b", "333333333333333333333c" };
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ => BuildEmbedHtmlResponse(trackIds)));
        var callNumber = 0;

        var runner = new RecordingStreamingProcessRunner
        {
            OnRunAsync = async (_, _, workingDir, onOutputLine, _) =>
            {
                var current = Interlocked.Increment(ref callNumber);
                if (current == 2)
                {
                    onOutputLine?.Invoke("Błąd audio key");
                    return new ProcessRunResult(1, null, "Błąd audio key");
                }

                await File.WriteAllTextAsync(Path.Combine(workingDir!, $"Track-{current}.m4a"), "m4a-data");
                onOutputLine?.Invoke($"Pobrano {current}");
                return new ProcessRunResult(0, $"Pobrano {current}", null);
            }
        };

        var provider = new SpotifyDirectProvider(
            CreateConfiguredOptions().Options,
            runner,
            limiter,
            new SpotifyEmbedTrackListResolver(httpClient));
        var outputDir = Path.Combine(_tempDirectory, "partial-out");

        var result = await provider.DownloadAsync(
            "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M",
            outputDir,
            "m4a");

        Assert.Equal(DownloadOutcome.PartiallyCompleted, result.Outcome);
        Assert.Equal(2, clock.RecordedDelays.Count);
        Assert.Equal(3, runner.Invocations.Count);
    }

    [Fact]
    public async Task DownloadAsync_falls_back_to_single_process_with_sampled_bulk_wait_when_playlist_cannot_be_resolved()
    {
        var clock = new FakeRateLimitClock();
        var random = new SequenceRateLimitRandom(0.6); // 3 + 0.6 * 5 = 6.0 s
        using var limiter = new RateLimiter(new RateLimitOptions(), clock, random);

        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var runner = new RecordingStreamingProcessRunner
        {
            OnRunAsync = async (_, _, workingDir, _, _) =>
            {
                await File.WriteAllTextAsync(Path.Combine(workingDir!, "Fallback - Song.mp3"), "data");
                return new ProcessRunResult(0, "Fallback OK", null);
            }
        };

        var provider = new SpotifyDirectProvider(
            CreateConfiguredOptions().Options,
            runner,
            limiter,
            new SpotifyEmbedTrackListResolver(httpClient));
        var outputDir = Path.Combine(_tempDirectory, "fallback-out");

        var result = await provider.DownloadAsync(
            "https://open.spotify.com/playlist/private12345678901234",
            outputDir,
            "mp3");

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(1, result.TotalFiles);
        var invocation = Assert.Single(runner.Invocations);
        var bulkIdx = invocation.Arguments.ToList().IndexOf("--bulk-wait-time");
        Assert.True(bulkIdx >= 0);
        Assert.Equal("6", invocation.Arguments[bulkIdx + 1]);
        Assert.Equal("https://open.spotify.com/playlist/private12345678901234", invocation.Arguments[^1]);
    }

    [Fact]
    public async Task DownloadAsync_flattens_audio_files_saved_in_subdirectories_for_JobFileScanner()
    {
        var clock = new FakeRateLimitClock();
        using var limiter = new RateLimiter(new RateLimitOptions(), clock, new SequenceRateLimitRandom(0.5));
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));

        var runner = new RecordingStreamingProcessRunner
        {
            OnRunAsync = async (_, _, workingDir, _, _) =>
            {
                var nestedDir = Path.Combine(workingDir!, "Album Folder", "Disc 1");
                Directory.CreateDirectory(nestedDir);
                await File.WriteAllTextAsync(Path.Combine(nestedDir, "Artist - Nested Track.mp3"), "nested-audio");
                return new ProcessRunResult(0, "OK", null);
            }
        };

        var provider = new SpotifyDirectProvider(
            CreateConfiguredOptions().Options,
            runner,
            limiter,
            new SpotifyEmbedTrackListResolver(httpClient));
        var outputDir = Path.Combine(_tempDirectory, "flatten-out");

        var result = await provider.DownloadAsync(
            "https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT",
            outputDir,
            "mp3");

        var scanned = await JobFileScanner.ScanAsync(outputDir);

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(1, result.TotalFiles);
        Assert.True(File.Exists(Path.Combine(outputDir, "Artist - Nested Track.mp3")));
        Assert.False(Directory.Exists(Path.Combine(outputDir, "Album Folder")));
        var scannedFile = Assert.Single(scanned);
        Assert.Equal("Artist - Nested Track.mp3", scannedFile.FileName);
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
        var provider = new SpotifyDirectProvider(options, new ProcessRunner(), limiter);
        var reports = new List<DownloadProgress>();

        var result = await provider.DownloadAsync(
            "https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT",
            outputDir,
            "mp3",
            new SynchronousProgress(reports.Add));

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(1, result.TotalFiles);
        Assert.Contains("Downloaded https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT", result.LastMessage);
        Assert.Contains(reports, r => r.LastMessage.Contains("Downloaded https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(outputDir, "Fake Artist - Song.mp3")));
    }

    [Fact]
    public async Task SpotifyEmbedTrackListResolver_extracts_unique_tracks_from_next_data_and_skips_http_for_single_track()
    {
        var handler = new StubHttpMessageHandler(_ =>
            BuildEmbedHtmlResponse(
            [
                "1111111111111111111111",
                "2222222222222222222222",
                "1111111111111111111111"
            ]));
        using var httpClient = new HttpClient(handler);
        var resolver = new SpotifyEmbedTrackListResolver(httpClient);

        var single = await resolver.ResolveTrackUrlsAsync("https://open.spotify.com/intl-pl/track/4cOdK2wGLETKBW3PvgPWqT?si=abc");
        Assert.Equal(0, handler.CallCount);
        Assert.Equal(["https://open.spotify.com/intl-pl/track/4cOdK2wGLETKBW3PvgPWqT?si=abc"], single);

        var album = await resolver.ResolveTrackUrlsAsync("https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy");
        Assert.Equal(1, handler.CallCount);
        Assert.Equal(
            [
                "https://open.spotify.com/track/1111111111111111111111",
                "https://open.spotify.com/track/2222222222222222222222"
            ],
            album);
    }

    [Fact]
    public async Task A_playlist_longer_than_the_embed_page_is_downloaded_whole()
    {
        var all = CreateTrackIds(130);
        var reader = new FakePlaylistReader(all);

        var (result, urls) = await RunPlaylistAsync(all[..100], reader);

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(130, result.TotalFiles);
        Assert.Equal(all.Select(id => $"https://open.spotify.com/track/{id}"), urls);
        Assert.Equal([PlaylistUrl], reader.Requests);
    }

    [Fact]
    public async Task A_playlist_of_exactly_one_hundred_tracks_completes()
    {
        var all = CreateTrackIds(100);

        var (result, urls) = await RunPlaylistAsync(all, new FakePlaylistReader(all));

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(100, urls.Count);
    }

    [Theory]
    [InlineData("en", true, "Only the first 100 tracks of the playlist were ordered, because the rest of the list could not be read: Spotify is throttling.")]
    [InlineData("pl", true, "Zamówiono tylko pierwsze 100 utworów playlisty, bo nie udało się odczytać reszty listy: Spotify is throttling.")]
    [InlineData("en", false, "Only the first 100 tracks of the playlist were ordered, because the rest of the list could not be read: reading playlists is not available")]
    public async Task A_playlist_whose_full_list_cannot_be_read_never_ends_as_completed(string language, bool hasReader, string expected)
    {
        using var culture = MusicSync.PcServer.Localization.ServerCulture.Use(System.Globalization.CultureInfo.GetCultureInfo(language));

        var (result, urls) = await RunPlaylistAsync(CreateTrackIds(100), hasReader ? new FakePlaylistReader(null) : null);

        Assert.Equal(DownloadOutcome.PartiallyCompleted, result.Outcome);
        Assert.Equal(expected, result.LastMessage);
        Assert.Equal(100, urls.Count);
    }

    [Fact]
    public async Task An_empty_full_list_does_not_make_the_first_hundred_complete()
    {
        var (result, urls) = await RunPlaylistAsync(CreateTrackIds(100), new FakePlaylistReader([]));

        Assert.Equal(DownloadOutcome.PartiallyCompleted, result.Outcome);
        Assert.Equal(100, urls.Count);
    }

    [Fact]
    public async Task The_registered_provider_uses_the_playlist_reader_of_the_server()
    {
        var all = CreateTrackIds(101);
        var configured = CreateConfiguredOptions().Options;
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ => BuildEmbedHtmlResponse(all[..100])));
        var runner = new RecordingStreamingProcessRunner();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSpotifyDirect(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SpotifyDirect:ExecutablePath"] = configured.ExecutablePath,
                ["SpotifyDirect:CredentialsPath"] = configured.CredentialsPath,
                ["SpotifyDirect:SearchPath"] = "false",
                ["SpotifyDirect:MinDelaySeconds"] = "0",
                ["SpotifyDirect:MaxDelaySeconds"] = "0"
            })
            .Build());
        services.Replace(ServiceDescriptor.Singleton<IStreamingProcessRunner>(runner));
        services.Replace(ServiceDescriptor.Singleton<ISpotifyTrackListResolver>(new SpotifyEmbedTrackListResolver(httpClient)));
        services.AddSingleton<IPlaylistReader>(new FakePlaylistReader(all));
        await using var provider = services.BuildServiceProvider();

        await provider.GetRequiredService<SpotifyDirectProvider>().DownloadAsync(PlaylistUrl, Path.Combine(_tempDirectory, "di"), "mp3");

        Assert.Equal(101, runner.Invocations.Count);
    }

    [Fact]
    public async Task A_shorter_list_is_complete_and_is_not_read_again()
    {
        var reader = new FakePlaylistReader(null);

        var (result, urls) = await RunPlaylistAsync(CreateTrackIds(99), reader);

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(99, urls.Count);
        Assert.Empty(reader.Requests);
    }

    [Fact]
    public async Task An_album_with_a_cut_list_goes_to_the_tool_as_a_whole()
    {
        const string album = "https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy";

        var (result, urls) = await RunPlaylistAsync(CreateTrackIds(100), new FakePlaylistReader(null), album);

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal([album], urls);
    }

    private const string PlaylistUrl = "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M";

    private static string[] CreateTrackIds(int count) =>
        [.. Enumerable.Range(1, count).Select(i => i.ToString("D22", System.Globalization.CultureInfo.InvariantCulture))];

    /// <summary>Runs the provider with an embed page that lists <paramref name="listedIds"/>; returns the addresses given to the tool.</summary>
    private async Task<(DownloadResult Result, IReadOnlyList<string> Urls)> RunPlaylistAsync(
        string[] listedIds,
        IPlaylistReader? reader,
        string url = PlaylistUrl)
    {
        using var limiter = new RateLimiter(new RateLimitOptions { MinDelay = TimeSpan.Zero, MaxDelay = TimeSpan.Zero });
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ => BuildEmbedHtmlResponse(listedIds)));
        var runner = new RecordingStreamingProcessRunner
        {
            OnRunAsync = async (_, arguments, workingDir, _, _) =>
            {
                await File.WriteAllTextAsync(Path.Combine(workingDir!, $"{arguments[^1].Split('/')[^1]}.mp3"), "audio");
                return new ProcessRunResult(0, "OK", null);
            }
        };
        var provider = new SpotifyDirectProvider(
            CreateConfiguredOptions().Options, runner, limiter, new SpotifyEmbedTrackListResolver(httpClient), playlistReader: reader);

        var result = await provider.DownloadAsync(url, Path.Combine(_tempDirectory, "long-list"), "mp3");
        return (result, [.. runner.Invocations.Select(run => run.Arguments[^1])]);
    }

    /// <summary>Returns the given tracks, or fails when there are none.</summary>
    private sealed class FakePlaylistReader(string[]? trackIds) : IPlaylistReader
    {
        public List<string> Requests { get; } = [];

        public Task<PlaylistSnapshotResponse> ReadAsync(string canonicalUrl, CancellationToken cancellationToken = default)
        {
            Requests.Add(canonicalUrl);
            return trackIds is null
                ? Task.FromException<PlaylistSnapshotResponse>(new PlaylistReadException("Spotify is throttling."))
                : Task.FromResult(new PlaylistSnapshotResponse(
                    canonicalUrl, "Long", [.. trackIds.Select(id => new PlaylistTrackDto(id, "Song", ["Artist"], "Album", 1))]));
        }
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

    private static HttpResponseMessage BuildEmbedHtmlResponse(IReadOnlyList<string> trackIds)
    {
        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            props = new
            {
                pageProps = new
                {
                    state = new
                    {
                        data = new
                        {
                            entity = new
                            {
                                trackList = trackIds.Select(id => new { uri = $"spotify:track:{id}" }).ToArray()
                            }
                        }
                    }
                }
            }
        });

        var html = $"""
            <!DOCTYPE html>
            <html>
            <body>
            <script id="__NEXT_DATA__" type="application/json">{payload}</script>
            </body>
            </html>
            """;

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html")
        };
    }

    private sealed class RecordingStreamingProcessRunner : IStreamingProcessRunner
    {
        public List<(string FileName, IReadOnlyList<string> Arguments, string? WorkingDirectory)> Invocations { get; } = [];

        public Func<string, IReadOnlyList<string>, string?, Action<string>?, CancellationToken, Task<ProcessRunResult>>? OnRunAsync { get; init; }

        public Task<ProcessRunResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            Action<string>? onOutputLine = null,
            CancellationToken cancellationToken = default)
        {
            lock (Invocations)
            {
                Invocations.Add((fileName, arguments, workingDirectory));
            }

            if (OnRunAsync is not null)
            {
                return OnRunAsync(fileName, arguments, workingDirectory, onOutputLine, cancellationToken);
            }

            onOutputLine?.Invoke("OK");
            return Task.FromResult(new ProcessRunResult(0, "OK", null));
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _callCount);
            return Task.FromResult(responder(request));
        }
    }

    private sealed class SynchronousProgress(Action<DownloadProgress> callback) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => callback(value);
    }
}
