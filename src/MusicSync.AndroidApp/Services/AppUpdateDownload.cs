using System.Globalization;
using System.Security.Cryptography;

namespace MusicSync.AndroidApp.Services;

/// <summary>Plik SHA256SUMS.txt z wydania (format <c>sha256sum</c>: „hash  nazwa” albo „hash *nazwa”).</summary>
public static class AppUpdateChecksums
{
    /// <summary>Nazwa pliku → suma SHA-256 małymi literami (64 znaki hex). Wiersze w innej postaci są pomijane.</summary>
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
    /// <summary>Plik ma rozmiar z wydania i sumę z SHA256SUMS.txt.</summary>
    Verified,

    /// <summary>SHA256SUMS.txt nie ma wpisu dla MusicSync.apk albo nie udało się go pobrać.</summary>
    MissingChecksum,

    /// <summary>Pobrany plik ma inny rozmiar niż podany w wydaniu (plik usunięty).</summary>
    SizeMismatch,

    /// <summary>Suma SHA-256 nie zgadza się z SHA256SUMS.txt (plik usunięty).</summary>
    ChecksumMismatch,

    /// <summary>Brak sieci albo błąd serwera w trakcie pobierania (plik usunięty).</summary>
    NetworkError
}

public sealed record AppUpdateDownloadResult(AppUpdateDownloadStatus Status, string? ApkPath = null, string? Detail = null);

/// <summary>
/// Pobiera MusicSync.apk z wydania do katalogu w cache aplikacji i sprawdza go przed instalacją:
/// rozmiar zgodny z wydaniem i suma SHA-256 zgodna z SHA256SUMS.txt. Plik, który nie przejdzie
/// sprawdzenia, jest usuwany — do instalatora trafia tylko zweryfikowany APK.
/// </summary>
public sealed class AppUpdateDownloader
{
    private const int MaxChecksumsBytes = 64 * 1024;

    private readonly HttpClient _http;
    private readonly string _directory;

    public AppUpdateDownloader(HttpClient http, string directory)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _directory = string.IsNullOrWhiteSpace(directory) ? throw new ArgumentException("Brak katalogu.", nameof(directory)) : directory;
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
                Detail: $"{GitHubReleasesClient.ChecksumsAssetName} nie zawiera sumy dla {release.Apk.Name}.");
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
                    Detail: string.Create(CultureInfo.InvariantCulture, $"Rozmiar {size} B zamiast {release.Apk.Size} B."));
            }

            if (!string.Equals(hash, expectedHash, StringComparison.Ordinal))
            {
                Delete(partialPath);
                return new AppUpdateDownloadResult(AppUpdateDownloadStatus.ChecksumMismatch, Detail: $"Suma {hash} zamiast {expectedHash}.");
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
            // Także anulowanie: nie zostawiamy połowy pliku.
            Delete(partialPath);
            throw;
        }
    }

    private async Task<string> DownloadTextAsync(Uri url, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxChecksumsBytes)
            {
                throw new HttpRequestException($"{GitHubReleasesClient.ChecksumsAssetName} jest za duży.");
            }

            buffer.Write(chunk, 0, read);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    private async Task<(long Size, string Hash)> DownloadFileAsync(
        AppUpdateAsset asset,
        string path,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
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
                    // Więcej niż w wydaniu: dalsze pobieranie nie ma sensu, wynik i tak będzie odrzucony.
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
        ex is HttpRequestException or IOException ||
        (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);
}
