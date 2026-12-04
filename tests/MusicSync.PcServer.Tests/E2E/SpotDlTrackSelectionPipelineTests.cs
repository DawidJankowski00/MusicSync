using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using MusicSync.PcServer.Endpoints;
using MusicSync.PcServer.Tests.Auth;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.E2E;

/// <summary>
/// Testy pipeline dla MS-25 z udawanym <c>spotdl</c> (skrypt PowerShell):
/// uzupełnianie <c>trackId</c> z pliku <c>.spotdl</c>, pobieranie tylko wybranych <c>trackIds</c> oraz walidacja w endpointach.
/// </summary>
public sealed class SpotDlTrackSelectionPipelineTests : IDisposable
{
    private const string PlaylistUrl = "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M";

    private static readonly (string TrackId, string Artist, string Title)[] Tracks =
    [
        ("4uLU6hMCjMI75M1A2tKUQC", "Artysta Pierwszy", "Utwór Łąka"),
        ("11dFghVXANMlKmJXsNCbNl", "Second Artist", "Song Two"),
        ("3n3Ppam7vgaVa1iaRUc9Lp", "Third Artist", "Song Three")
    ];

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "musicsync-track-select-" + Guid.NewGuid().ToString("N"));

    public SpotDlTrackSelectionPipelineTests()
    {
        Directory.CreateDirectory(FixturesDir);
        Directory.CreateDirectory(ToolsDir);
        foreach (var (_, artist, title) in Tracks)
        {
            File.WriteAllBytes(
                Path.Combine(FixturesDir, $"{artist} - {title}.mp3"),
                Id3Tags.CreateTaggedMp3(title, artist, "MS-25 Playlist"));
        }

        var metadata = new
        {
            songs = Tracks.Select(t => new
            {
                name = t.Title,
                artist = t.Artist,
                artists = new[] { t.Artist },
                song_id = t.TrackId,
                url = $"https://open.spotify.com/track/{t.TrackId}"
            }).ToArray()
        };
        File.WriteAllText(CatalogJsonPath, JsonSerializer.Serialize(metadata));
    }

    private string FixturesDir => Path.Combine(_root, "fixtures");
    private string ToolsDir => Path.Combine(_root, "tools");
    private string CatalogJsonPath => Path.Combine(_root, "catalog.json");
    private string ArgsLog => Path.Combine(_root, "spotdl-args.txt");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task Full_playlist_job_populates_trackId_from_spotdl_metadata_file()
    {
        await using var factory = CreateFactory();
        using var client = JobApi.CreateClient(factory);

        var jobId = await JobApi.PostSpotDlJobAsync(client, PlaylistUrl);
        var status = await JobApi.WaitForFinishAsync(client, jobId, TimeSpan.FromSeconds(60));

        Assert.True(status.Status == JobStatus.Completed, $"{status.Status}: {status.LastMessage}");
        Assert.Equal(3, status.TotalFiles);
        Assert.Equal(3, status.Files.Count);
        Assert.DoesNotContain(".spotdl", status.LastMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("Downloaded ", status.LastMessage, StringComparison.Ordinal);

        foreach (var (trackId, artist, title) in Tracks)
        {
            var fileName = $"{artist} - {title}.mp3";
            var dto = Assert.Single(status.Files, f => f.FileName == fileName);
            Assert.Equal(trackId, dto.TrackId);

            var downloaded = await JobApi.DownloadFileAsync(client, jobId, fileName);
            Assert.Equal(dto.Sha256, Convert.ToHexStringLower(SHA256.HashData(downloaded)));
        }

        var args = File.ReadAllLines(ArgsLog);
        Assert.Equal("download", args[0]);
        Assert.Equal(PlaylistUrl, args[1]);
        var saveIdx = Array.IndexOf(args, "--save-file");
        Assert.True(saveIdx >= 0, "spotdl nie dostał --save-file: " + string.Join(' ', args));
        Assert.EndsWith(Path.Combine(jobId.ToString("N"), "job.spotdl"), args[saveIdx + 1]);
    }

    [Fact]
    public async Task Job_with_trackIds_passes_individual_track_urls_to_spotdl_and_downloads_only_requested_tracks()
    {
        await using var factory = CreateFactory();
        using var client = JobApi.CreateClient(factory);

        // Celowo dublujemy drugi identyfikator ze spacjami, żeby sprawdzić deduplikację w JobsEndpoints.
        var request = new CreateJobRequest(
            PlaylistUrl,
            DownloadEngine.SpotDl,
            "mp3",
            null,
            ["4uLU6hMCjMI75M1A2tKUQC", " 3n3Ppam7vgaVa1iaRUc9Lp ", "3n3Ppam7vgaVa1iaRUc9Lp"]);

        using var postResponse = await client.PostAsJsonAsync("/api/jobs", request, MusicSyncJson.Options);
        Assert.Equal(HttpStatusCode.Accepted, postResponse.StatusCode);
        using var doc = JsonDocument.Parse(await postResponse.Content.ReadAsStringAsync());
        var jobId = doc.RootElement.GetProperty("jobId").GetGuid();

        var status = await JobApi.WaitForFinishAsync(client, jobId, TimeSpan.FromSeconds(60));

        Assert.True(status.Status == JobStatus.Completed, $"{status.Status}: {status.LastMessage}");
        Assert.Equal(2, status.TotalFiles);
        Assert.Equal(2, status.ReadyFiles);
        Assert.Equal(2, status.Files.Count);
        Assert.DoesNotContain(".spotdl", status.LastMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("Downloaded ", status.LastMessage, StringComparison.Ordinal);
        Assert.Equal(
            ["4uLU6hMCjMI75M1A2tKUQC", "3n3Ppam7vgaVa1iaRUc9Lp"],
            status.Files.Select(f => f.TrackId).OrderBy(id => id, StringComparer.Ordinal).OrderByDescending(id => id == "4uLU6hMCjMI75M1A2tKUQC"));
        Assert.DoesNotContain(status.Files, f => f.TrackId == "11dFghVXANMlKmJXsNCbNl");

        var args = File.ReadAllLines(ArgsLog);
        Assert.Equal("download", args[0]);
        Assert.Equal("https://open.spotify.com/track/4uLU6hMCjMI75M1A2tKUQC", args[1]);
        Assert.Equal("https://open.spotify.com/track/3n3Ppam7vgaVa1iaRUc9Lp", args[2]);
        Assert.Equal("--output", args[3]);
        Assert.DoesNotContain(PlaylistUrl, args);
    }

    [Theory]
    [InlineData("empty", 0)]
    [InlineData("too-short", 1)]
    [InlineData("bad-chars", 1)]
    [InlineData("too-many", JobsEndpoints.MaxTrackIds + 1)]
    public async Task Jobs_endpoint_rejects_invalid_trackIds_with_BadRequest(string kind, int count)
    {
        await using var factory = CreateFactory();
        using var client = JobApi.CreateClient(factory);

        List<string> ids = kind switch
        {
            "empty" => [],
            "too-short" => ["short123"],
            "bad-chars" => ["4uLU6hMCjMI75M1A2tKU!!"],
            "too-many" => Enumerable.Range(0, count).Select(i => $"4uLU6hMCjMI75M1A2{i:D5}").ToList(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        var request = new CreateJobRequest(PlaylistUrl, DownloadEngine.SpotDl, "mp3", null, ids);
        using var response = await client.PostAsJsonAsync("/api/jobs", request, MusicSyncJson.Options);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private MusicSyncServerFactory CreateFactory()
    {
        var script = Path.Combine(_root, "fake-spotdl-track-select.ps1");
        File.WriteAllText(script, $$"""
            $args | Set-Content -LiteralPath '{{ArgsLog}}' -Encoding UTF8
            $outIdx = [Array]::IndexOf($args, '--output')
            $outDir = Split-Path -Parent $args[$outIdx + 1]
            $saveIdx = [Array]::IndexOf($args, '--save-file')
            $savePath = if ($saveIdx -ge 0) { $args[$saveIdx + 1] } else { $null }

            $inputs = @()
            for ($i = 1; $i -lt $args.Length; $i++) {
                if ($args[$i].StartsWith('--')) { break }
                $inputs += $args[$i]
            }

            $catalog = Get-Content -LiteralPath '{{CatalogJsonPath}}' -Raw -Encoding UTF8 | ConvertFrom-Json
            $selected = @()
            if ($inputs.Count -eq 1 -and $inputs[0] -like '*/playlist/*') {
                $selected = @($catalog.songs)
            }
            else {
                $wantedIds = @($inputs | ForEach-Object { ($_ -split '/')[-1] })
                $selected = @($catalog.songs | Where-Object { $wantedIds -contains $_.song_id })
            }

            [Console]::Out.WriteLine("Found $($selected.Count) songs in Selection")
            [Console]::Out.Flush()

            foreach ($song in $selected) {
                $fileName = "$($song.artist) - $($song.name).mp3"
                Copy-Item -LiteralPath (Join-Path '{{FixturesDir}}' $fileName) -Destination (Join-Path $outDir $fileName)
                [Console]::Out.WriteLine('Downloaded "' + $song.artist + ' - ' + $song.name + '"')
                [Console]::Out.Flush()
            }

            if ($savePath) {
                $payload = @{ songs = @($selected) } | ConvertTo-Json -Depth 5
                [System.IO.File]::WriteAllText($savePath, $payload, [System.Text.UTF8Encoding]::new($false))
                # Symulujemy zawinięty przez rich komunikat spotDL kończący się na "b.spotdl".
                [Console]::Out.WriteLine("Saved $($selected.Count) songs to C:\temp\musicsync\downloads\jo")
                [Console]::Out.WriteLine("b.spotdl")
                [Console]::Out.Flush()
            }

            exit 0
            """);

        return new MusicSyncServerFactory(extraSettings: new Dictionary<string, string?>
        {
            ["Tools:ToolsDirectory"] = ToolsDir,
            ["Server:WorkDirectory"] = Path.Combine(_root, "downloads"),
            ["SpotDl:ExecutablePath"] = "powershell.exe",
            ["SpotDl:PrefixArguments:0"] = "-NoProfile",
            ["SpotDl:PrefixArguments:1"] = "-NonInteractive",
            ["SpotDl:PrefixArguments:2"] = "-ExecutionPolicy",
            ["SpotDl:PrefixArguments:3"] = "Bypass",
            ["SpotDl:PrefixArguments:4"] = "-File",
            ["SpotDl:PrefixArguments:5"] = script
        });
    }
}
