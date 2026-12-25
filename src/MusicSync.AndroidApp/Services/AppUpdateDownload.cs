using System.Globalization;
using System.Security.Cryptography;

namespace MusicSync.AndroidApp.Services;

/// <summary>The SHA256SUMS.txt file of a release (<c>sha256sum</c> format: "hash  name" or "hash *name").</summary>
public static class AppUpdateChecksums
{
    /// <summary>File name → lowercase SHA-256 checksum (64 hex characters). Lines in any other form are skipped.</summary>
    public static IReadOnlyDictionary<string, string> Parse(string? text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rawLine in (text ?? string.Empty).Split('\n'))
        {
            var line = rawLine.Trim();
            var separator = line.IndexOfAny([' ', '\t']);
            if (separator != 64)
            {
                continue;
            }

            var hash = line[..64];
            if (!hash.All(Uri.IsHexDigit))
            {
                continue;
            }

            var name = line[64..].TrimStart(' ', '\t');
            if (name.StartsWith('*'))
            {
                name = name[1..];
            }

            if (name.Length > 0)
            {
                result[name] = hash.ToLowerInvariant();
            }
        }

        return result;
    }
}

public enum AppUpdateDownloadStatus
{
    /// <summary>The file has the release size and the checksum from SHA256SUMS.txt.</summary>
    Verified,

    /// <summary>SHA256SUMS.txt has no entry for MusicSync.apk or could not be downloaded.</summary>
    MissingChecksum,

    /// <summary>The downloaded file has a different size than the release says (file deleted).</summary>
    SizeMismatch,

    /// <summary>The SHA-256 checksum does not match SHA256SUMS.txt (file deleted).</summary>
    ChecksumMismatch,

    /// <summary>No network or a server error during the download (file deleted).</summary>
    NetworkError
}

public sealed record AppUpdateDownloadResult(AppUpdateDownloadStatus Status, string? ApkPath = null, string? Detail = null);

/// <summary>
/// Downloads MusicSync.apk from a release into a folder in the app cache and checks it before installing:
/// the size matches the release and the SHA-256 checksum matches SHA256SUMS.txt. A file that fails the
/// check is deleted, so only a verified APK reaches the installer.
/// </summary>
public sealed class AppUpdateDownloader
{
    private const int MaxChecksumsBytes = 64 * 1024;

    private readonly HttpClient _http;
    private readonly string _directory;

    /// <summary>A download that gets no data for this long ends with <see cref="AppUpdateDownloadStatus.NetworkError"/>.</summary>
    public TimeSpan StallTimeout { get; init; } = StalledRead.DefaultLimit;

    public AppUpdateDownloader(HttpClient http, string directory)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _directory = string.IsNullOrWhiteSpace(directory) ? throw new ArgumentException("Directory is required.", nameof(directory)) : directory;
    }

    public async Task<AppUpdateDownloadResult> DownloadAsync(
        AppUpdateRelease release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        Directory.CreateDirectory(_directory);
        DeleteOldFiles();

        string checksumsText;
        try
        {
            checksumsText = await DownloadTextAsync(release.Checksums.DownloadUrl, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsNetworkFailure(ex, cancellationToken))
        {
            return new AppUpdateDownloadResult(AppUpdateDownloadStatus.NetworkError, Detail: ex.Message);
        }

        if (!AppUpdateChecksums.Parse(checksumsText).TryGetValue(release.Apk.Name, out var expectedHash))
        {
            return new AppUpdateDownloadResult(
                AppUpdateDownloadStatus.MissingChecksum,
                Detail: $"{GitHubReleasesClient.ChecksumsAssetName} has no checksum for {release.Apk.Name}.");
        }

        var finalPath = Path.Combine(_directory, $"MusicSync-{release.Version}.apk");
        var partialPath = finalPath + ".part";
        try
        {
            var (size, hash) = await DownloadFileAsync(release.Apk, partialPath, progress, cancellationToken).ConfigureAwait(false);
            if (size != release.Apk.Size)
            {
                Delete(partialPath);
                return new AppUpdateDownloadResult(
                    AppUpdateDownloadStatus.SizeMismatch,
                    Detail: string.Create(CultureInfo.InvariantCulture, $"Size {size} B instead of {release.Apk.Size} B."));
            }

            if (!string.Equals(hash, expectedHash, StringComparison.Ordinal))
            {
                Delete(partialPath);
                return new AppUpdateDownloadResult(AppUpdateDownloadStatus.ChecksumMismatch, Detail: $"Checksum {hash} instead of {expectedHash}.");
            }

            File.Move(partialPath, finalPath, overwrite: true);
            return new AppUpdateDownloadResult(AppUpdateDownloadStatus.Verified, finalPath);
        }
        catch (Exception ex) when (IsNetworkFailure(ex, cancellationToken))
        {
            Delete(partialPath);
            return new AppUpdateDownloadResult(AppUpdateDownloadStatus.NetworkError, Detail: ex.Message);
        }
        catch
        {
            // Cancellation too: no half-written file is left behind.
            Delete(partialPath);
            throw;
        }
    }

    private async Task<string> DownloadTextAsync(Uri url, CancellationToken cancellationToken)
    {
        var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        var bodyFinished = false;
        try
        {
            response.EnsureSuccessStatusCode();
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            while ((read = await stream.ReadWithLimitAsync(chunk, StallTimeout, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxChecksumsBytes)
                {
                    throw new HttpRequestException($"{GitHubReleasesClient.ChecksumsAssetName} is too large.");
                }

                buffer.Write(chunk, 0, read);
            }

            bodyFinished = true;
            return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
        }
        finally
        {
            StalledRead.Release(response, bodyFinished);
        }
    }

    private async Task<(long Size, string Hash)> DownloadFileAsync(
        AppUpdateAsset asset,
        string path,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var response = await _http.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        var bodyFinished = false;
        try
        {
            response.EnsureSuccessStatusCode();
            var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            await using (var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await source.ReadWithLimitAsync(buffer, StallTimeout, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > asset.Size)
                    {
                        // More than the release says: downloading further is pointless, the result would be rejected anyway.
                        break;
                    }

                    sha.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    progress?.Report((double)total / asset.Size);
                }
            }

            bodyFinished = true;
            return (total, Convert.ToHexStringLower(sha.GetHashAndReset()));
        }
        finally
        {
            StalledRead.Release(response, bodyFinished);
        }
    }

    private void DeleteOldFiles()
    {
        foreach (var file in Directory.EnumerateFiles(_directory, "MusicSync-*.apk*"))
        {
            Delete(file);
        }
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool IsNetworkFailure(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException or IOException or TimeoutException ||
        (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);
}
