using MusicSync.PcServer.Tests.Auth;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.E2E;

/// <summary>
/// Prawdziwy przebieg: serwer uruchamia zainstalowany spotDL (YouTube + FFmpeg) dla 3-utworowej playlisty,
/// a test pobiera pliki przez HTTP i sprawdza tagi ID3. Wymaga sieci, więc działa tylko na żądanie:
/// <c>MUSICSYNC_E2E_PLAYLIST_URL</c> = publiczna playlista Spotify z 3 utworami i spotdl w PATH
/// (albo <c>MUSICSYNC_E2E_SPOTDL</c> = pełna ścieżka). Pliki trafiają do folderu tymczasowego, usuwanego po teście.
/// </summary>
public sealed class SpotDlRealE2ETests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "musicsync-e2e-real-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [SpotDlE2EFact]
    public async Task Three_track_playlist_downloads_as_tagged_mp3_files()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Tools:ToolsDirectory"] = Path.Combine(_root, "tools"),
            ["Server:WorkDirectory"] = Path.Combine(_root, "downloads")
        };
        if (SpotDlE2EFactAttribute.ConfiguredSpotDl is { } spotDl)
        {
            settings["SpotDl:ExecutablePath"] = spotDl;
        }

        await using var factory = new MusicSyncServerFactory(extraSettings: settings);
        using var client = JobApi.CreateClient(factory);

        var jobId = await JobApi.PostSpotDlJobAsync(client, SpotDlE2EFactAttribute.PlaylistUrl!);
        var status = await JobApi.WaitForFinishAsync(client, jobId, TimeSpan.FromMinutes(15));

        Assert.True(status.Status == JobStatus.Completed, $"{status.Status}: {status.LastMessage}");
        Assert.Equal(3, status.Files.Count);

        foreach (var file in status.Files)
        {
            Assert.EndsWith(".mp3", file.FileName, StringComparison.OrdinalIgnoreCase);
            var bytes = await JobApi.DownloadFileAsync(client, jobId, file.FileName);
            Assert.Equal(file.SizeBytes, bytes.LongLength);

            var tags = Id3Tags.ReadTextFrames(bytes);
            Assert.True(tags is not null, $"{file.FileName}: brak nagłówka ID3v2.3/2.4");
            Assert.False(string.IsNullOrWhiteSpace(tags.GetValueOrDefault("TIT2")), $"{file.FileName}: brak tytułu (TIT2)");
            Assert.False(string.IsNullOrWhiteSpace(tags.GetValueOrDefault("TPE1")), $"{file.FileName}: brak wykonawcy (TPE1)");
        }
    }
}

/// <summary>Pomija test E2E (z podanym powodem), gdy nie ma adresu playlisty albo programu spotdl.</summary>
public sealed class SpotDlE2EFactAttribute : FactAttribute
{
    public const string PlaylistVariable = "MUSICSYNC_E2E_PLAYLIST_URL";
    public const string SpotDlVariable = "MUSICSYNC_E2E_SPOTDL";

    public SpotDlE2EFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(PlaylistUrl))
        {
            Skip = $"Test E2E z prawdziwym spotDL: ustaw {PlaylistVariable} na publiczną playlistę Spotify z 3 utworami.";
        }
        else if (ConfiguredSpotDl is null && FindOnPath() is null)
        {
            Skip = $"Test E2E: brak spotdl w PATH (pip install spotdl) ani w {SpotDlVariable}.";
        }
    }

    public static string? PlaylistUrl => Environment.GetEnvironmentVariable(PlaylistVariable);

    public static string? ConfiguredSpotDl =>
        Environment.GetEnvironmentVariable(SpotDlVariable) is { Length: > 0 } path && File.Exists(path) ? path : null;

    private static string? FindOnPath() =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(dir => new[] { Path.Combine(dir, "spotdl.exe"), Path.Combine(dir, "spotdl") })
            .FirstOrDefault(File.Exists);
}
