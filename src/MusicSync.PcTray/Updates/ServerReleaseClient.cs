using System.Net;
using System.Text.Json;

namespace MusicSync.PcTray.Updates;

/// <summary>A file attached to a release (GitHub Releases asset).</summary>
public sealed record ReleaseAsset(string Name, long Size, Uri DownloadUrl);

/// <summary>The latest stable release with the PC installer and its checksums.</summary>
public sealed record ServerRelease(string Tag, ReleaseVersion Version, ReleaseAsset Installer, ReleaseAsset Checksums);

public enum ReleaseLookupStatus
{
    /// <summary>A stable release with MusicSync-Server-Setup.exe and SHA256SUMS.txt.</summary>
    Found,

    /// <summary>The latest release is a draft or a pre-release: nothing to offer.</summary>
    NoStableRelease,

    /// <summary>
    /// HTTP 404: the repository has no published release yet, or it is not visible
    /// to an anonymous client (a private repository).
    /// </summary>
    NotFound,

    /// <summary>The release has no installer or no checksums file, or its tag is malformed.</summary>
    InvalidRelease,

    /// <summary>No network, a timeout or a server error.</summary>
    NetworkError,

    /// <summary>GitHub rejected the request (unauthenticated rate limit: 403/429).</summary>
    RateLimited
}

public sealed record ReleaseLookup(ReleaseLookupStatus Status, ServerRelease? Release = null, string? Detail = null);

/// <summary>Source of the latest release information (in production: the public GitHub API).</summary>
public interface IServerReleaseSource
{
    Task<ReleaseLookup> GetLatestAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Client of the public GitHub Releases API, without a key: <c>GET /repos/{owner}/{repo}/releases/latest</c>.
/// No network error escapes as an exception; only the caller's cancellation does.
/// </summary>
public sealed class GitHubServerReleaseClient : IServerReleaseSource
{
    public const string DefaultApiBase = "https://api.github.com";
    public const string Repository = "DawidJankowski00/MusicSync";
    public const string InstallerAssetName = "MusicSync-Server-Setup.exe";
    public const string ChecksumsAssetName = "SHA256SUMS.txt";

    /// <summary>A generic client name: GitHub requires a User-Agent; it carries no user data.</summary>
    public const string UserAgent = "MusicSync-Server";

    private readonly HttpClient _http;
    private readonly Uri _latestUrl;

    /// <param name="apiBase">API address; <see cref="DefaultApiBase"/> by default, another one only for a fake release server.</param>
    public GitHubServerReleaseClient(HttpClient http, string? apiBase = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        var root = string.IsNullOrWhiteSpace(apiBase) ? DefaultApiBase : apiBase.Trim();
        _latestUrl = new Uri($"{root.TrimEnd('/')}/repos/{Repository}/releases/latest", UriKind.Absolute);
    }

    public async Task<ReleaseLookup> GetLatestAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _latestUrl);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (UpdateNetwork.IsFailure(ex, cancellationToken))
        {
            return new ReleaseLookup(ReleaseLookupStatus.NetworkError, Detail: ex.Message);
        }

        using (response)
        {
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                return new ReleaseLookup(ReleaseLookupStatus.RateLimited, Detail: $"HTTP {(int)response.StatusCode}");
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new ReleaseLookup(ReleaseLookupStatus.NotFound, Detail: "HTTP 404");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new ReleaseLookup(ReleaseLookupStatus.NetworkError, Detail: $"HTTP {(int)response.StatusCode}");
            }

            string json;
            try
            {
                json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (UpdateNetwork.IsFailure(ex, cancellationToken))
            {
                return new ReleaseLookup(ReleaseLookupStatus.NetworkError, Detail: ex.Message);
            }

            return ParseLatest(json);
        }
    }

    /// <summary>A <c>releases/latest</c> answer → the release with both files, or the reason there is none.</summary>
    public static ReleaseLookup ParseLatest(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            return new ReleaseLookup(ReleaseLookupStatus.InvalidRelease, Detail: ex.Message);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new ReleaseLookup(ReleaseLookupStatus.InvalidRelease, Detail: "The response is not a JSON object.");
            }

            if (GetBool(root, "draft") || GetBool(root, "prerelease"))
            {
                return new ReleaseLookup(ReleaseLookupStatus.NoStableRelease);
            }

            var tag = GetString(root, "tag_name");
            if (!ReleaseVersion.TryParse(tag, out var version, out var isPrerelease))
            {
                return new ReleaseLookup(ReleaseLookupStatus.InvalidRelease, Detail: $"Tag \"{tag}\" is not in the vMAJOR.MINOR.PATCH form.");
            }

            if (isPrerelease)
            {
                return new ReleaseLookup(ReleaseLookupStatus.NoStableRelease);
            }

            ReleaseAsset? installer = null;
            ReleaseAsset? checksums = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (TryReadAsset(asset) is not { } parsed)
                    {
                        continue;
                    }

                    if (string.Equals(parsed.Name, InstallerAssetName, StringComparison.Ordinal))
                    {
                        installer = parsed;
                    }
                    else if (string.Equals(parsed.Name, ChecksumsAssetName, StringComparison.Ordinal))
                    {
                        checksums = parsed;
                    }
                }
            }

            if (installer is null || checksums is null)
            {
                return new ReleaseLookup(
                    ReleaseLookupStatus.InvalidRelease,
                    Detail: $"Release {tag} does not have the {InstallerAssetName} and {ChecksumsAssetName} files.");
            }

            return new ReleaseLookup(ReleaseLookupStatus.Found, new ServerRelease(tag!, version, installer, checksums));
        }
    }

    private static ReleaseAsset? TryReadAsset(JsonElement asset)
    {
        if (asset.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var name = GetString(asset, "name");
        var url = GetString(asset, "browser_download_url");
        var size = asset.TryGetProperty("size", out var sizeElement) && sizeElement.TryGetInt64(out var value) ? value : -1;
        if (string.IsNullOrEmpty(name) || size <= 0 || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        // The host and scheme are checked by the downloader, so a bad URL is reported instead of hidden.
        return new ReleaseAsset(name, size, uri);
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool GetBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}

internal static class UpdateNetwork
{
    /// <summary>A network failure to report as a result; the caller's own cancellation is not one.</summary>
    public static bool IsFailure(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException or IOException ||
        (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);
}
