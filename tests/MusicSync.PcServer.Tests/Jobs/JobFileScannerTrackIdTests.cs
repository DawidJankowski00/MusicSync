using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.Jobs;

/// <summary>
/// Testy jednostkowe mapowania plik → Spotify <c>trackId</c> w <see cref="JobFileScanner"/> oraz obsługi
/// <c>trackIds</c> w <see cref="JobQueueService"/> dla silników bez <see cref="ITrackSelectionDownloadProvider"/>.
/// </summary>
public sealed class JobFileScannerTrackIdTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "musicsync-scanner-tests-" + Guid.NewGuid().ToString("N"));

    public JobFileScannerTrackIdTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_maps_trackId_from_spotdl_array_and_handles_sanitized_punctuation()
    {
        var bytes1 = "mp3-one"u8.ToArray();
        var bytes2 = "mp3-two"u8.ToArray();
        await File.WriteAllBytesAsync(Path.Combine(_tempDir, "AC_DC - Who Made Who_.mp3"), bytes1);
        await File.WriteAllBytesAsync(Path.Combine(_tempDir, "Żółć, Gość - Ścieżka Życia.mp3"), bytes2);

        var songs = new[]
        {
            new
            {
                name = "Who Made Who?",
                artist = "AC/DC",
                artists = new[] { "AC/DC" },
                song_id = "4uLU6hMCjMI75M1A2tKUQC"
            },
            new
            {
                name = "Ścieżka Życia",
                artist = "Żółć",
                artists = new[] { "Żółć", "Gość" },
                song_id = "11dFghVXANMlKmJXsNCbNl"
            }
        };
        await File.WriteAllTextAsync(
            Path.Combine(_tempDir, "job.spotdl"),
            JsonSerializer.Serialize(songs),
            Encoding.UTF8);

        var files = await JobFileScanner.ScanAsync(_tempDir);

        Assert.Collection(
            files,
            first =>
            {
                Assert.Equal("AC_DC - Who Made Who_.mp3", first.FileName);
                Assert.Equal("4uLU6hMCjMI75M1A2tKUQC", first.TrackId);
                Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes1)), first.Sha256);
            },
            second =>
            {
                Assert.Equal("Żółć, Gość - Ścieżka Życia.mp3", second.FileName);
                Assert.Equal("11dFghVXANMlKmJXsNCbNl", second.TrackId);
            });
    }

    [Fact]
    public async Task ScanAsync_supports_songs_wrapper_and_bracket_id_fallback()
    {
        await File.WriteAllBytesAsync(Path.Combine(_tempDir, "Alpha - One.mp3"), "one"u8.ToArray());
        await File.WriteAllBytesAsync(Path.Combine(_tempDir, "Custom Name [3n3Ppam7vgaVa1iaRUc9Lp].mp3"), "two"u8.ToArray());

        var payload = new
        {
            songs = new[]
            {
                new
                {
                    name = "One",
                    artists = new[] { "Alpha" },
                    url = "https://open.spotify.com/track/4uLU6hMCjMI75M1A2tKUQC"
                }
            }
        };
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "custom.spotdl"), JsonSerializer.Serialize(payload));

        var files = await JobFileScanner.ScanAsync(_tempDir);

        var first = Assert.Single(files, f => f.FileName == "Alpha - One.mp3");
        Assert.Equal("4uLU6hMCjMI75M1A2tKUQC", first.TrackId);

        var second = Assert.Single(files, f => f.FileName == "Custom Name [3n3Ppam7vgaVa1iaRUc9Lp].mp3");
        Assert.Equal("3n3Ppam7vgaVa1iaRUc9Lp", second.TrackId);
    }

    [Fact]
    public async Task ScanAsync_leaves_trackId_null_when_metadata_is_missing_or_corrupt()
    {
        await File.WriteAllBytesAsync(Path.Combine(_tempDir, "Track.mp3"), "audio"u8.ToArray());
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "job.spotdl"), "{ not-valid-json");

        var files = await JobFileScanner.ScanAsync(_tempDir);

        var single = Assert.Single(files);
        Assert.Equal("Track.mp3", single.FileName);
        Assert.Null(single.TrackId);
    }

    [Fact]
    public async Task ScanAsync_matches_spotdl_sanitize_string_quotes_colons_and_dropped_chars()
    {
        // Wiele plików w jednym katalogu wyklucza awaryjne dopasowanie jedynego utworu.
        await File.WriteAllBytesAsync(Path.Combine(_tempDir, "Artist - Song- 'Live'.mp3"), "one"u8.ToArray());
        await File.WriteAllBytesAsync(Path.Combine(_tempDir, "ACDC - Say 'Hello'.mp3"), "two"u8.ToArray());
        await File.WriteAllBytesAsync(Path.Combine(_tempDir, "Band - A B.mp3"), "three"u8.ToArray());

        var songs = new[]
        {
            new
            {
                name = "Song: \"Live\"",
                artist = "Artist",
                artists = new[] { "Artist" },
                song_id = "4uLU6hMCjMI75M1A2tKUQC"
            },
            new
            {
                name = "Say \"Hello\"?",
                artist = "AC/DC",
                artists = new[] { "AC/DC" },
                song_id = "11dFghVXANMlKmJXsNCbNl"
            },
            new
            {
                name = "A / B",
                artist = "Band",
                artists = new[] { "Band" },
                song_id = "3n3Ppam7vgaVa1iaRUc9Lp"
            }
        };
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "job.spotdl"), JsonSerializer.Serialize(songs), Encoding.UTF8);

        var files = await JobFileScanner.ScanAsync(_tempDir);

        Assert.Equal("4uLU6hMCjMI75M1A2tKUQC", Assert.Single(files, f => f.FileName == "Artist - Song- 'Live'.mp3").TrackId);
        Assert.Equal("11dFghVXANMlKmJXsNCbNl", Assert.Single(files, f => f.FileName == "ACDC - Say 'Hello'.mp3").TrackId);
        Assert.Equal("3n3Ppam7vgaVa1iaRUc9Lp", Assert.Single(files, f => f.FileName == "Band - A B.mp3").TrackId);
    }

    [Fact]
    public async Task JobQueueService_fails_cleanly_when_trackIds_is_used_with_provider_without_track_selection()
    {
        var services = new ServiceCollection();
        services.AddMusicSyncJobQueue(o => o.DownloadsDirectory = Path.Combine(_tempDir, "dl"));
        services.AddDownloadProvider(DownloadEngine.SpotifyDirect, new BasicOnlyProvider());
        await using var sp = services.BuildServiceProvider();
        var queue = sp.GetRequiredService<JobQueueService>();

        await queue.StartAsync(CancellationToken.None);
        try
        {
            var jobId = await queue.EnqueueAsync(new CreateJobRequest(
                "https://open.spotify.com/playlist/abc",
                DownloadEngine.SpotifyDirect,
                "mp3",
                null,
                ["4uLU6hMCjMI75M1A2tKUQC"]));

            var deadline = DateTime.UtcNow.AddSeconds(5);
            JobStatusResponse? status = null;
            while (DateTime.UtcNow < deadline)
            {
                status = queue.GetJob(jobId);
                if (status?.Status is JobStatus.Completed or JobStatus.PartiallyCompleted or JobStatus.Failed)
                {
                    break;
                }

                await Task.Delay(20);
            }

            Assert.NotNull(status);
            Assert.Equal(JobStatus.Failed, status.Status);
            Assert.Contains("trackIds", status.LastMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    private sealed class BasicOnlyProvider : IDownloadProvider
    {
        public DownloadEngine Engine => DownloadEngine.SpotifyDirect;

        public Task<DownloadResult> DownloadAsync(
            string url,
            string outputDirectory,
            string audioFormat,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DownloadResult(DownloadOutcome.Completed, 0, "OK"));
    }
}
