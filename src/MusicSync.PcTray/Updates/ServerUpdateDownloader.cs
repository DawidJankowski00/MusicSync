using System.Globalization;
using System.Security.Cryptography;
using MusicSync.PcServer.Configuration;

namespace MusicSync.PcTray.Updates;

/// <summary>The SHA256SUMS.txt file of a release (<c>sha256sum</c> format: "hash  name" or "hash *name").</summary>
public static class ReleaseChecksums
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

public enum UpdateDownloadStatus
{
    /// <summary>The installer has the release size and the checksum from SHA256SUMS.txt.</summary>
    Verified,

    /// <summary>A download URL is not https or not on a GitHub download host (nothing is downloaded from it).</summary>
    HostNotAllowed,

    /// <summary>SHA256SUMS.txt has no entry for the installer.</summary>
    MissingChecksum,

    /// <summary>The downloaded file has a different size than the release says (file deleted).</summary>
    SizeMismatch,

    /// <summary>The SHA-256 checksum does not match SHA256SUMS.txt (file deleted).</summary>
    ChecksumMismatch,

    /// <summary>No network or a server error during the download (file deleted).</summary>
    NetworkError,

    /// <summary>The updates folder cannot be written (disk full, no access).</summary>
    StorageError
}

public sealed record UpdateDownloadResult(UpdateDownloadStatus Status, string? InstallerPath = null, string? Detail = null);

/// <summary>
/// Downloads MusicSync-Server-Setup.exe of a release into <c>%LOCALAPPDATA%\MusicSync\updates</c> and checks it
/// before anything runs it: https from a GitHub download host only (also after redirects), the size from the
/// release and the SHA-256 checksum from SHA256SUMS.txt. The file is written under a temporary name and gets its
/// final name only after the checks, so a file that failed them never stays behind.
/// </summary>
/// <summary>Downloads and verifies a release installer (behind an interface for the update coordinator's tests).</summary>
public interface IServerUpdateDownloader
{
    Task<UpdateDownloadResult> DownloadAsync(ServerRelease release, IProgress<double>? progress = null, CancellationToken cancellationToken = default);
}

public sealed class ServerUpdateDownloader : IServerUpdateDownloader
{
    /// <summary>
    /// Hosts a release download may come from: the <c>browser_download_url</c> on github.com redirects to one of
    /// the asset hosts.
    /// </summary>
    public static IReadOnlySet<string> AllowedHosts { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com"
    };

    private const int MaxChecksumsBytes = 64 * 1024;
    private const string FilePrefix = "MusicSync-Server-Setup-";

    private readonly HttpClient _http;
    private readonly string _directory;
    private readonly Uri? _testOrigin;

    /// <param name="testOrigin">
    /// Only for a manual test against a fake release server (<see cref="UpdateEndpoint"/>): one extra origin on this
    /// computer (http or https on a loopback address) that downloads may also come from. Any other address is ignored.
    /// </param>
    public ServerUpdateDownloader(HttpClient http, string directory, Uri? testOrigin = null)
    {
        _testOrigin = testOrigin is { IsAbsoluteUri: true, IsLoopback: true } ? testOrigin : null;
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _directory = string.IsNullOrWhiteSpace(directory)
            ? throw new ArgumentException("Directory is required.", nameof(directory))
            : directory;
    }

    /// <summary><c>%LOCALAPPDATA%\MusicSync\updates</c> (or under <paramref name="localAppDataRoot"/> in tests).</summary>
    public static string DefaultDirectory(string? localAppDataRoot = null) =>
        Path.Combine(
            string.IsNullOrWhiteSpace(localAppDataRoot)
                ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : localAppDataRoot,
            ServerPaths.AppFolderName,
            "updates");

    public static bool IsAllowedDownloadUrl(Uri? url) =>
        url is { IsAbsoluteUri: true } &&
        url.Scheme == Uri.UriSchemeHttps &&
        AllowedHosts.Contains(url.Host);

    private bool IsAllowed(Uri? url) =>
        IsAllowedDownloadUrl(url) ||
        (_testOrigin is not null && url is { IsAbsoluteUri: true } &&
         Uri.Compare(url, _testOrigin, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0);

    public async Task<UpdateDownloadResult> DownloadAsync(
        ServerRelease release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);

        foreach (var asset in new[] { release.Checksums, release.Installer })
        {
            if (!IsAllowed(asset.DownloadUrl))
            {
                return new UpdateDownloadResult(UpdateDownloadStatus.HostNotAllowed, Detail: $"{asset.Name}: {asset.DownloadUrl}");
            }
        }

        try
        {
            Directory.CreateDirectory(_directory);
            DeleteOldFiles();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new UpdateDownloadResult(UpdateDownloadStatus.StorageError, Detail: ex.Message);
        }

        string checksumsText;
        try
        {
            checksumsText = await DownloadTextAsync(release.Checksums.DownloadUrl, cancellationToken).ConfigureAwait(false);
        }
        catch (DisallowedRedirectException ex)
        {
            return new UpdateDownloadResult(UpdateDownloadStatus.HostNotAllowed, Detail: ex.Message);
        }
        catch (Exception ex) when (UpdateNetwork.IsFailure(ex, cancellationToken))
        {
            return new UpdateDownloadResult(UpdateDownloadStatus.NetworkError, Detail: ex.Message);
        }

        if (!ReleaseChecksums.Parse(checksumsText).TryGetValue(release.Installer.Name, out var expectedHash))
        {
            return new UpdateDownloadResult(
                UpdateDownloadStatus.MissingChecksum,
                Detail: $"{GitHubServerReleaseClient.ChecksumsAssetName} has no checksum for {release.Installer.Name}.");
        }

        var finalPath = Path.Combine(_directory, $"{FilePrefix}{release.Version}.exe");
        var partialPath = finalPath + ".part";
        try
        {
            var (size, hash) = await DownloadFileAsync(release.Installer, partialPath, progress, cancellationToken).ConfigureAwait(false);
            if (size != release.Installer.Size)
            {
                Delete(partialPath);
                return new UpdateDownloadResult(
                    UpdateDownloadStatus.SizeMismatch,
                    Detail: string.Create(CultureInfo.InvariantCulture, $"Size {size} B instead of {release.Installer.Size} B."));
            }

            if (!string.Equals(hash, expectedHash, StringComparison.Ordinal))
            {
                Delete(partialPath);
                return new UpdateDownloadResult(UpdateDownloadStatus.ChecksumMismatch, Detail: $"Checksum {hash} instead of {expectedHash}.");
            }

            File.Move(partialPath, finalPath, overwrite: true);
            return new UpdateDownloadResult(UpdateDownloadStatus.Verified, finalPath);
        }
        catch (DisallowedRedirectException ex)
        {
            Delete(partialPath);
            return new UpdateDownloadResult(UpdateDownloadStatus.HostNotAllowed, Detail: ex.Message);
        }
        catch (Exception ex) when (UpdateNetwork.IsFailure(ex, cancellationToken))
        {
            Delete(partialPath);
            return new UpdateDownloadResult(
                ex is IOException && ex is not HttpIOException ? UpdateDownloadStatus.StorageError : UpdateDownloadStatus.NetworkError,
                Detail: ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            Delete(partialPath);
            return new UpdateDownloadResult(UpdateDownloadStatus.StorageError, Detail: ex.Message);
        }
        catch
        {
            // Cancellation too: no half-written file is left behind.
            Delete(partialPath);
            throw;
        }
    }

    private async Task<HttpResponseMessage> GetAsync(Uri url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", GitHubServerReleaseClient.UserAgent);
        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

        // HttpClient follows redirects itself: the final address must be a GitHub download host as well.
        var finalUrl = response.RequestMessage?.RequestUri ?? url;
        if (!IsAllowed(finalUrl))
        {
            response.Dispose();
            throw new DisallowedRedirectException($"Redirected to {finalUrl}.");
        }

        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new HttpRequestException($"HTTP {status} for {url}.");
        }

        return response;
    }

    private async Task<string> DownloadTextAsync(Uri url, CancellationToken cancellationToken)
    {
        using var response = await GetAsync(url, cancellationToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxChecksumsBytes)
            {
                throw new HttpRequestException($"{GitHubServerReleaseClient.ChecksumsAssetName} is too large.");
            }

            buffer.Write(chunk, 0, read);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    private async Task<(long Size, string Hash)> DownloadFileAsync(
        ReleaseAsset asset,
        string path,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await GetAsync(asset.DownloadUrl, cancellationToken).ConfigureAwait(false);
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
        await using (var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > asset.Size)
                {
                    // More than the release says: the result would be rejected anyway.
                    break;
                }

                sha.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                progress?.Report((double)total / asset.Size);
            }
        }

        return (total, Convert.ToHexStringLower(sha.GetHashAndReset()));
    }

    private void DeleteOldFiles()
    {
        foreach (var file in Directory.EnumerateFiles(_directory, FilePrefix + "*"))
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

    private sealed class DisallowedRedirectException(string message) : Exception(message);
}
