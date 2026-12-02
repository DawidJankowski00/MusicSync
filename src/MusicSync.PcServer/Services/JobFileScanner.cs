using System.Security.Cryptography;
using MusicSync.Shared;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Skanuje katalog roboczy zadania w poszukiwaniu gotowych plików audio i wylicza ich skróty SHA-256.
/// </summary>
public static class JobFileScanner
{
    private static readonly HashSet<string> AllowedAudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3",
        ".m4a",
        ".flac",
        ".opus",
        ".ogg",
        ".wav",
        ".aac"
    };

    public static async Task<List<TrackFileDto>> ScanAsync(
        string jobDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobDirectory);

        if (!Directory.Exists(jobDirectory))
        {
            return [];
        }

        var files = Directory.EnumerateFiles(jobDirectory, "*", SearchOption.TopDirectoryOnly)
            .Select(path => new FileInfo(path))
            .Where(info => AllowedAudioExtensions.Contains(info.Extension))
            .OrderBy(info => info.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var result = new List<TrackFileDto>(files.Count);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await using var stream = File.OpenRead(file.FullName);
            var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            var sha256 = Convert.ToHexStringLower(hash);

            result.Add(new TrackFileDto(file.Name, file.Length, sha256));
        }

        return result;
    }
}
