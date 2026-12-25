using System.ComponentModel;
using MusicSync.PcServer.Providers;

namespace MusicSync.PcServer.Tests.SpotDl;

public sealed class SpotDlProviderTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "musicsync-spotdl-tests-" + Guid.NewGuid().ToString("N"));

    public SpotDlProviderTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void BuildArguments_builds_expected_spotdl_arguments_and_rejects_injection_or_invalid_inputs()
    {
        var provider = new SpotDlProvider(new SpotDlProviderOptions
        {
            FfmpegPath = @"C:\tools\ffmpeg\bin\ffmpeg.exe"
        });

        var outputDir = Path.Combine(_tempRoot, "job-args");
        const string urlWithAmpersand = "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M?si=abc&pt=xyz";

        var args = provider.BuildArguments(urlWithAmpersand, outputDir, "MP3");

        Assert.Equal(
            [
                "download",
                urlWithAmpersand,
                "--output",
                Path.Combine(outputDir, "{artist} - {title} [ms-{track-id}].{output-ext}"),
                "--format",
                "mp3",
                "--ffmpeg",
                @"C:\tools\ffmpeg\bin\ffmpeg.exe"
            ],
            args);

        Assert.Throws<ArgumentException>(() => provider.BuildArguments("ftp://open.spotify.com/track/1", outputDir, "mp3"));
        Assert.Throws<ArgumentException>(() => provider.BuildArguments("https://open.spotify.com/track/1\n--exec calc", outputDir, "mp3"));
        Assert.Throws<ArgumentException>(() => provider.BuildArguments(urlWithAmpersand, outputDir, "mp3; calc"));
        Assert.Throws<ArgumentException>(() => provider.BuildArguments("--exec", outputDir, "mp3"));
    }

    [Fact]
    public async Task DownloadAsync_succeeds_with_fake_spotdl_script_reports_progress_and_counts_audio_files()
    {
        var outputDir = Path.Combine(_tempRoot, "job-success");
        const string url = "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M?si=abc&pt=xyz";

        var scriptPath = WriteFakeSpotDlScript(
            "fake-spotdl-success.ps1",
            $$"""
            $outIdx = [Array]::IndexOf($args, '--output')
            $outDir = Split-Path -Parent $args[$outIdx + 1]
            if ($args[1] -ne '{{url}}') {
                [Console]::Error.WriteLine("URL mismatch: $($args[1])")
                exit 2
            }
            [Console]::Out.WriteLine('Found 2 songs in Test')
            [Console]::Out.Flush()
            [System.IO.File]::WriteAllText((Join-Path $outDir 'Artist A - Song 1.mp3'), 'audio-1')
            [System.IO.File]::WriteAllText((Join-Path $outDir 'Artist A - Song 1.lrc'), 'lyrics-1')
            [Console]::Out.WriteLine('Downloaded "Artist A - Song 1"')
            [Console]::Out.Flush()
            [System.IO.File]::WriteAllText((Join-Path $outDir 'Artist B - Song 2.mp3'), 'audio-2')
            [Console]::Out.WriteLine('Downloaded 2 songs')
            [Console]::Out.Flush()
            exit 0
            """);

        var provider = CreatePowerShellProvider(scriptPath);
        var reports = new List<DownloadProgress>();
        var progress = new SyncProgress(reports.Add);

        var result = await provider.DownloadAsync(url, outputDir, "mp3", progress);

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(2, result.TotalFiles);
        Assert.Equal("Downloaded 2 songs", result.LastMessage);

        Assert.Contains(reports, r => r.TotalFiles == 2 && r.LastMessage.Contains("Found 2 songs", StringComparison.Ordinal));
        Assert.Contains(reports, r => r.TotalFiles == 2 && r.ReadyFiles == 2 && r.LastMessage == "Downloaded 2 songs");
    }

    [Fact]
    public async Task DownloadAsync_returns_PartiallyCompleted_when_some_files_downloaded_before_error()
    {
        var outputDir = Path.Combine(_tempRoot, "job-partial-err");
        var scriptPath = WriteFakeSpotDlScript(
            "fake-spotdl-partial-err.ps1",
            """
            $outIdx = [Array]::IndexOf($args, '--output')
            $outDir = Split-Path -Parent $args[$outIdx + 1]
            [Console]::Out.WriteLine('Found 3 songs in Test')
            [Console]::Out.Flush()
            [System.IO.File]::WriteAllText((Join-Path $outDir 'Track 1.mp3'), 'audio-1')
            [Console]::Error.WriteLine('AudioProviderError: lookup failed')
            [Console]::Error.Flush()
            exit 1
            """);

        var provider = CreatePowerShellProvider(scriptPath);
        var result = await provider.DownloadAsync("https://open.spotify.com/playlist/partial1", outputDir, "mp3");

        Assert.Equal(DownloadOutcome.PartiallyCompleted, result.Outcome);
        Assert.Equal(3, result.TotalFiles);
        Assert.Contains("AudioProviderError", result.LastMessage);
    }

    [Fact]
    public async Task DownloadAsync_reports_the_error_line_when_a_status_line_arrives_after_it_on_the_other_stream()
    {
        // stdout i stderr są czytane równolegle: tu błąd przychodzi wyraźnie wcześniej niż późniejsza linia statusu,
        // więc „ostatnia linia” to zawsze status — przy kodzie ≠ 0 komunikat ma mimo to wskazać błąd.
        var outputDir = Path.Combine(_tempRoot, "job-error-then-status");
        var scriptPath = WriteFakeSpotDlScript(
            "fake-spotdl-error-then-status.ps1",
            """
            [Console]::Error.WriteLine('AudioProviderError: lookup failed')
            [Console]::Error.Flush()
            Start-Sleep -Milliseconds 400
            [Console]::Out.WriteLine('Found 3 songs in Test')
            [Console]::Out.Flush()
            exit 1
            """);

        var provider = CreatePowerShellProvider(scriptPath);
        var result = await provider.DownloadAsync("https://open.spotify.com/playlist/partial2", outputDir, "mp3");

        Assert.Equal(DownloadOutcome.Failed, result.Outcome);
        Assert.Equal("AudioProviderError: lookup failed", result.LastMessage);
    }

    [Fact]
    public async Task DownloadAsync_returns_PartiallyCompleted_when_exit_zero_but_fewer_files_than_found()
    {
        var outputDir = Path.Combine(_tempRoot, "job-partial-zero");
        var scriptPath = WriteFakeSpotDlScript(
            "fake-spotdl-partial-zero.ps1",
            """
            $outIdx = [Array]::IndexOf($args, '--output')
            $outDir = Split-Path -Parent $args[$outIdx + 1]
            [Console]::Out.WriteLine('Found 3 songs in Test')
            [System.IO.File]::WriteAllText((Join-Path $outDir 'Track 1.mp3'), 'audio-1')
            [System.IO.File]::WriteAllText((Join-Path $outDir 'Track 2.mp3'), 'audio-2')
            [Console]::Out.WriteLine('Finished with skipped track')
            exit 0
            """);

        var provider = CreatePowerShellProvider(scriptPath);
        var result = await provider.DownloadAsync("https://open.spotify.com/playlist/partial2", outputDir, "mp3");

        Assert.Equal(DownloadOutcome.PartiallyCompleted, result.Outcome);
        Assert.Equal(3, result.TotalFiles);
        Assert.Equal("Finished with skipped track", result.LastMessage);
    }

    [Fact]
    public async Task DownloadAsync_returns_Failed_on_nonzero_exit_with_no_files()
    {
        var outputDir = Path.Combine(_tempRoot, "job-failed");
        var scriptPath = WriteFakeSpotDlScript(
            "fake-spotdl-failed.ps1",
            """
            [Console]::Error.WriteLine('Error: playlist not found')
            [Console]::Error.Flush()
            exit 1
            """);

        var provider = CreatePowerShellProvider(scriptPath);
        var result = await provider.DownloadAsync("https://open.spotify.com/playlist/missing", outputDir, "mp3");

        Assert.Equal(DownloadOutcome.Failed, result.Outcome);
        Assert.Equal(0, result.TotalFiles);
        Assert.Contains("playlist not found", result.LastMessage);
    }

    [Fact]
    public async Task DownloadAsync_suggests_retrying_when_spotdl_may_still_be_downloading()
    {
        var provider = new SpotDlProvider(
            new SpotDlProviderOptions { ExecutablePath = "spotdl" },
            new MissingProcessRunner());

        var result = await provider.DownloadAsync(
            "https://open.spotify.com/playlist/missing",
            Path.Combine(_tempRoot, "job-missing"),
            "mp3");

        Assert.Equal(DownloadOutcome.Failed, result.Outcome);
        Assert.Contains("try again in a moment", result.LastMessage, StringComparison.Ordinal);
        Assert.Contains("pip install spotdl", result.LastMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DownloadAsync_kills_process_and_throws_OperationCanceledException_on_cancellation()
    {
        var outputDir = Path.Combine(_tempRoot, "job-cancel");
        var scriptPath = WriteFakeSpotDlScript(
            "fake-spotdl-cancel.ps1",
            """
            [Console]::Out.WriteLine('Started long download')
            [Console]::Out.Flush()
            Start-Sleep -Seconds 30
            """);

        var provider = CreatePowerShellProvider(scriptPath);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var progress = new SyncProgress(p =>
        {
            if (p.LastMessage.Contains("Started long download", StringComparison.Ordinal))
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.DownloadAsync("https://open.spotify.com/playlist/cancel", outputDir, "mp3", progress, cts.Token));
    }

    private string WriteFakeSpotDlScript(string fileName, string content)
    {
        var path = Path.Combine(_tempRoot, fileName);
        File.WriteAllText(path, content);
        return path;
    }

    private static SpotDlProvider CreatePowerShellProvider(string scriptPath) =>
        new(new SpotDlProviderOptions
        {
            ExecutablePath = "powershell.exe",
            PrefixArguments = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath]
        });

    private sealed class MissingProcessRunner : IStreamingProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            Action<string>? onOutputLine = null,
            CancellationToken cancellationToken = default) =>
            throw new Win32Exception("The system cannot find the file specified.");
    }

    private sealed class SyncProgress(Action<DownloadProgress> onReport) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => onReport(value);
    }
}
