using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.Jobs;

/// <summary>Two different tracks with the same artist and title in one spotDL job both arrive, each with its own ID.</summary>
public sealed class SameNameTracksTests : IDisposable
{
    private const string AlbumVersion = "4uLU6hMCjMI75M1A2tKUQC";
    private const string Remaster = "11dFghVXANMlKmJXsNCbNl";
    private const string Other = "3n3Ppam7vgaVa1iaRUc9Lp";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "musicsync-same-name-" + Guid.NewGuid().ToString("N"));

    public SameNameTracksTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("Song", "Song")]
    [InlineData("Song", "SONG")]
    public async Task Both_tracks_arrive_with_their_own_file_and_id(string firstTitle, string secondTitle)
    {
        var files = await RunJobAsync(new SpotDlProviderOptions(), (AlbumVersion, firstTitle), (Remaster, secondTitle), (Other, "Another"));

        Assert.Equal(
            [
                ($"Artist - {firstTitle} [{AlbumVersion}].mp3", AlbumVersion),
                ($"Artist - {secondTitle} [{Remaster}].mp3", Remaster),
                ("Artist - Another.mp3", Other)
            ],
            files.Select(f => (f.FileName, f.TrackId)).OrderBy(f => f.TrackId == Other ? 2 : f.TrackId == Remaster ? 1 : 0));
        Assert.Equal(3, files.Select(f => f.Sha256).Distinct().Count());
    }

    [Fact]
    public async Task Without_a_clash_the_names_stay_readable_and_every_file_has_its_id()
    {
        // A title that spotDL changes in the file name, and one that ends like an ID in brackets does.
        var files = await RunJobAsync(new SpotDlProviderOptions(), (AlbumVersion, "Who Made Who?"), (Other, "Song [Live at Wembley]"));

        Assert.Equal(
            [("Artist - Song [Live at Wembley].mp3", Other), ("Artist - Who Made Who.mp3", AlbumVersion)],
            files.Select(f => (f.FileName, f.TrackId!)));
    }

    [Fact]
    public async Task When_only_one_of_two_same_named_tracks_is_downloaded_it_still_has_its_id()
    {
        var files = await RunJobAsync(new SpotDlProviderOptions(), failing: AlbumVersion, (AlbumVersion, "Song"), (Remaster, "Song"));

        Assert.Equal(("Artist - Song.mp3", Remaster), Assert.Single(files.Select(f => (f.FileName, f.TrackId!))));
    }

    [Fact]
    public async Task A_template_with_its_own_track_id_is_left_alone()
    {
        var files = await RunJobAsync(
            new SpotDlProviderOptions { OutputTemplate = "{title} [{track-id}].{output-ext}" }, (AlbumVersion, "Song"));

        Assert.Equal(($"Song [{AlbumVersion}].mp3", AlbumVersion), Assert.Single(files.Select(f => (f.FileName, f.TrackId!))));
    }

    [Fact]
    public async Task The_scanner_gives_same_named_files_their_own_ids()
    {
        File.WriteAllText(Path.Combine(_root, $"Artist - Song [{AlbumVersion}].mp3"), "one");
        File.WriteAllText(Path.Combine(_root, $"Artist - Song [{Remaster}].mp3"), "two");
        File.WriteAllText(Path.Combine(_root, "job.spotdl"), Metadata((AlbumVersion, "Song"), (Remaster, "Song")));

        var files = await JobFileScanner.ScanAsync(_root);

        Assert.Equal([Remaster, AlbumVersion], files.Select(f => f.TrackId));
    }

    [Fact]
    public void A_taken_readable_name_is_never_overwritten()
    {
        File.WriteAllText(Path.Combine(_root, "Artist - Song.mp3"), "old");
        File.WriteAllText(Path.Combine(_root, $"Artist - Song [ms-{Remaster}].mp3"), "new");

        var trackIds = SpotDlFileNames.Restore(_root);

        Assert.Equal("old", File.ReadAllText(Path.Combine(_root, "Artist - Song.mp3")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(_root, $"Artist - Song [{Remaster}].mp3")));
        Assert.Equal([KeyValuePair.Create($"Artist - Song [{Remaster}].mp3", Remaster)], trackIds);
    }

    [Fact]
    public async Task A_cancelled_job_also_gets_the_readable_names()
    {
        File.WriteAllText(Path.Combine(_root, $"Artist - Song [ms-{Remaster}].mp3"), "finished before the cancel");

        var file = Assert.Single(await JobFileScanner.ScanAsync(_root));

        Assert.Equal(("Artist - Song.mp3", Remaster), (file.FileName, file.TrackId!));
    }

    private Task<List<TrackFileDto>> RunJobAsync(SpotDlProviderOptions options, params (string Id, string Title)[] tracks) =>
        RunJobAsync(options, failing: null, tracks);

    /// <summary>A job through the real queue, provider and scanner; only the spotDL process is a fake.</summary>
    private async Task<List<TrackFileDto>> RunJobAsync(SpotDlProviderOptions options, string? failing, params (string Id, string Title)[] tracks)
    {
        var services = new ServiceCollection();
        services.AddMusicSyncJobQueue(o => o.DownloadsDirectory = _root);
        services.AddDownloadProvider(DownloadEngine.SpotDl, new SpotDlProvider(options, new FakeSpotDl(tracks, failing)));
        await using var provider = services.BuildServiceProvider();
        var queue = provider.GetRequiredService<JobQueueService>();
        await queue.StartAsync(CancellationToken.None);
        try
        {
            var job = await queue.EnqueueAsync(new CreateJobRequest(
                "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M", DownloadEngine.SpotDl, "mp3", TrackIds: [.. tracks.Select(t => t.Id)]));
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                if (queue.GetJob(job) is { Status: JobStatus.Completed or JobStatus.PartiallyCompleted or JobStatus.Failed } status)
                {
                    Assert.Equal(failing is null ? JobStatus.Completed : JobStatus.PartiallyCompleted, status.Status);
                    return status.Files;
                }

                await Task.Delay(15);
            }

            throw new TimeoutException("The job did not end.");
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    private static string Metadata(params (string Id, string Title)[] tracks) =>
        JsonSerializer.Serialize(tracks.Select(t => new { name = t.Title, artist = "Artist", artists = new[] { "Artist" }, song_id = t.Id }));

    /// <summary>Names files by the template and skips a name that exists, like spotDL (also on Windows, by letter case).</summary>
    private sealed class FakeSpotDl((string Id, string Title)[] tracks, string? failing) : IStreamingProcessRunner
    {
        public async Task<ProcessRunResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            Action<string>? onOutputLine = null,
            CancellationToken cancellationToken = default)
        {
            var args = arguments.ToList();
            var template = args[args.IndexOf("--output") + 1];
            onOutputLine?.Invoke($"Found {tracks.Length} songs in Test");
            foreach (var (id, title) in tracks)
            {
                if (id == failing)
                {
                    onOutputLine?.Invoke("LookupError: no results");
                    continue;
                }

                var path = template
                    .Replace("{artist}", "Artist")
                    .Replace("{title}", Regex.Replace(title, @"[/?\\*|<>]", string.Empty))
                    .Replace("{track-id}", id)
                    .Replace("{output-ext}", "mp3");
                if (Directory.EnumerateFiles(workingDirectory!).Any(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase)))
                {
                    onOutputLine?.Invoke($"Skipping Artist - {title} (file already exists)");
                    continue;
                }

                await File.WriteAllTextAsync(path, id, cancellationToken);
                onOutputLine?.Invoke($"Downloaded \"Artist - {title}\"");
            }

            await File.WriteAllTextAsync(args[args.IndexOf("--save-file") + 1], Metadata(tracks), cancellationToken);
            return new ProcessRunResult(0, null, null);
        }
    }
}
