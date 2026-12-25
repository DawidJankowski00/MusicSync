using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using MusicSync.PcServer.Localization;
using MusicSync.PcServer.Resources;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Standalone spotDL for Windows: downloads <c>spotdl-&lt;version&gt;-win32.exe</c> from the latest spotDL
/// release (SHA-256 from the GitHub API) to <c>tools/spotdl.exe</c> and replaces it with a newer version on update.
/// The user does not need to install Python or pip.
/// </summary>
public sealed partial class ToolBootstrapper
{
    private const string SpotDlExecutableName = "spotdl.exe";

    /// <summary>File next to spotdl.exe with the version of the downloaded release (e.g. 4.6.0) — compared on update.</summary>
    private const string SpotDlVersionMarkerName = "spotdl.version";

    private const string Sha256DigestPrefix = "sha256:";

    /// <summary>Downloads spotDL when it is missing; every network or file error ends with a readable message, not an exception.</summary>
    private async Task<ToolInfo> TryDownloadStandaloneSpotDlAsync(CancellationToken cancellationToken)
    {
        try
        {
            var release = await GetLatestSpotDlReleaseAsync(cancellationToken).ConfigureAwait(false);
            return await DownloadStandaloneSpotDlAsync(release, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsSpotDlDownloadFailure(ex, cancellationToken))
        {
            var message = DescribeSpotDlDownloadFailure(ex);
            _logger.LogWarning(ex, "Could not download spotDL: {Message}", message);
            return new ToolInfo("spotdl", IsAvailable: false, ExecutablePath: null, Version: null, ToolSource.None, message);
        }
    }

    private async Task<ToolCommandResult> UpdateStandaloneSpotDlAsync(ToolInfo current, CancellationToken cancellationToken)
    {
        try
        {
            var release = await GetLatestSpotDlReleaseAsync(cancellationToken).ConfigureAwait(false);
            var installed = current.IsAvailable ? GetInstalledStandaloneVersion(current) : null;

            if (installed is not null && installed >= release.Version)
            {
                return new ToolCommandResult("spotdl", Succeeded: true, ExitCode: 0, ServerCulture.Format(ServerMessages.SpotDlUpToDate, FormatVersion(installed)));
            }

            await DownloadStandaloneSpotDlAsync(release, cancellationToken).ConfigureAwait(false);
            var output = installed is null
                ? ServerCulture.Format(ServerMessages.SpotDlDownloaded, FormatVersion(release.Version))
                : ServerCulture.Format(ServerMessages.SpotDlUpdated, FormatVersion(installed), FormatVersion(release.Version));
            return new ToolCommandResult("spotdl", Succeeded: true, ExitCode: 0, output);
        }
        catch (Exception ex) when (IsSpotDlDownloadFailure(ex, cancellationToken))
        {
            var message = DescribeSpotDlDownloadFailure(ex);
            _logger.LogWarning(ex, "spotDL update failed: {Message}", message);
            return new ToolCommandResult("spotdl", Succeeded: false, ExitCode: -1, Output: string.Empty, ErrorMessage: message);
        }
    }

    private async Task<SpotDlRelease> GetLatestSpotDlReleaseAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _options.SpotDlLatestReleaseApiUrl);
        // The GitHub API refuses requests without a User-Agent header.
        request.Headers.UserAgent.ParseAdd("MusicSync-PcServer");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");

        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (IsRateLimited(response))
        {
            throw new HttpRequestException(
                "GitHub rate limit exceeded.",
                inner: null,
                HttpStatusCode.TooManyRequests);
        }

        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

        var assetPattern = new Regex(_options.SpotDlAssetPattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        if (!document.RootElement.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("The GitHub answer has no list of spotDL release files.");
        }

        foreach (var asset in assets.EnumerateArray())
        {
            var name = GetString(asset, "name");
            var match = name is null ? Match.Empty : assetPattern.Match(name);
            if (!match.Success || !Version.TryParse(match.Groups["version"].Value, out var version))
            {
                continue;
            }

            var downloadUrl = GetString(asset, "browser_download_url");
            if (string.IsNullOrWhiteSpace(downloadUrl))
            {
                throw new InvalidDataException($"File '{name}' in the spotDL release has no download address.");
            }

            var digest = GetString(asset, "digest");
            if (digest is null || !digest.StartsWith(Sha256DigestPrefix, StringComparison.OrdinalIgnoreCase))
            {
                // Without a checksum from GitHub the file cannot be checked, so it is not downloaded.
                throw new InvalidDataException($"File '{name}' in the spotDL release has no SHA-256 checksum.");
            }

            return new SpotDlRelease(name!, version, downloadUrl, digest[Sha256DigestPrefix.Length..]);
        }

        throw new InvalidDataException("The latest spotDL release has no Windows file (spotdl-<version>-win32.exe).");
    }

    private async Task<ToolInfo> DownloadStandaloneSpotDlAsync(SpotDlRelease release, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Downloading spotDL {Version} ({Asset})...", FormatVersion(release.Version), release.AssetName);

        Directory.CreateDirectory(_options.ToolsDirectory);
        var tempPath = Path.Combine(_options.ToolsDirectory, $"spotdl.{Guid.NewGuid():N}.tmp");
        var finalPath = Path.GetFullPath(Path.Combine(_options.ToolsDirectory, SpotDlExecutableName));

        try
        {
            await DownloadToFileAsync(release.DownloadUrl, tempPath, cancellationToken).ConfigureAwait(false);
            await ToolChecksumVerifier.VerifyFileAsync(tempPath, release.Sha256, release.AssetName, cancellationToken)
                .ConfigureAwait(false);

            // Replace only after checking the checksum: a bad file never takes the place of a working spotDL.
            File.Move(tempPath, finalPath, overwrite: true);
        }
        finally
        {
            DeleteIfExists(tempPath);
        }

        await File.WriteAllTextAsync(
            Path.Combine(_options.ToolsDirectory, SpotDlVersionMarkerName),
            FormatVersion(release.Version),
            cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("spotDL {Version} saved in {Path}.", FormatVersion(release.Version), finalPath);

        var probed = await ProbeExecutableAsync("spotdl", finalPath, SpotDlVersionArgs, ToolSource.Downloaded, cancellationToken)
            .ConfigureAwait(false);

        return probed ?? new ToolInfo("spotdl", IsAvailable: true, finalPath, FormatVersion(release.Version), ToolSource.Downloaded);
    }

    /// <summary>Version from the marker file (written at download), and when it is missing — from <c>spotdl --version</c>.</summary>
    private Version? GetInstalledStandaloneVersion(ToolInfo current)
    {
        var markerPath = Path.Combine(_options.ToolsDirectory, SpotDlVersionMarkerName);
        try
        {
            if (File.Exists(markerPath) && ParseVersion(File.ReadAllText(markerPath)) is { } marked)
            {
                return marked;
            }
        }
        catch (IOException)
        {
            // Unreadable marker: spotdl --version will tell the version.
        }

        return ParseVersion(current.Version);
    }

    private static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = VersionInTextRegex().Match(text);
        return match.Success && Version.TryParse(match.Value, out var version) ? version : null;
    }

    private static string FormatVersion(Version version) => version.ToString();

    private static bool IsRateLimited(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.TooManyRequests ||
        (response.StatusCode == HttpStatusCode.Forbidden &&
         response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) &&
         remaining.Any(value => value.Trim() == "0"));

    private static bool IsSpotDlDownloadFailure(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException or InvalidDataException or JsonException or IOException or UnauthorizedAccessException
            or ToolChecksumMismatchException ||
        (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    /// <summary>A message for a person without technical knowledge: what happened and what to do, in the phone's language.</summary>
    private static string DescribeSpotDlDownloadFailure(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } =>
            ServerMessages.SpotDlDownloadRateLimited,
        HttpRequestException { StatusCode: null } or OperationCanceledException =>
            ServerMessages.SpotDlDownloadOffline,
        HttpRequestException http =>
            ServerCulture.Format(ServerMessages.SpotDlDownloadHttpError, (int)http.StatusCode!.Value),
        ToolChecksumMismatchException =>
            ServerMessages.SpotDlDownloadCorrupt,
        InvalidDataException or JsonException =>
            ServerCulture.Format(ServerMessages.SpotDlDownloadUnexpected, ex.Message),
        _ =>
            ServerCulture.Format(ServerMessages.SpotDlSaveFailed, ex.Message)
    };

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    [GeneratedRegex(@"\d+(?:\.\d+){1,3}", RegexOptions.CultureInvariant)]
    private static partial Regex VersionInTextRegex();

    private sealed record SpotDlRelease(string AssetName, Version Version, string DownloadUrl, string Sha256);
}
