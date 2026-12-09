using System.Net;
using System.Text.Json;

namespace MusicSync.AndroidApp.Services;

/// <summary>A file attached to a release (GitHub Releases asset).</summary>
public sealed record AppUpdateAsset(string Name, long Size, Uri DownloadUrl);

/// <summary>The latest stable release with the app: version from the tag, MusicSync.apk and SHA256SUMS.txt.</summary>
public sealed record AppUpdateRelease(string Tag, AppVersion Version, AppUpdateAsset Apk, AppUpdateAsset Checksums);

public enum AppUpdateLookupStatus
{
    /// <summary>There is a stable release with MusicSync.apk and SHA256SUMS.txt.</summary>
    Found,

    /// <summary>The repository has no stable release yet (404 or only pre-releases).</summary>
    NoRelease,

    /// <summary>A release without the required files or with a malformed tag.</summary>
    InvalidRelease,

    /// <summary>No network, a timeout or a server error.</summary>
    NetworkError,

    /// <summary>GitHub rejected the request (unauthenticated rate limit: 403/429).</summary>
    RateLimited
}

public sealed record AppUpdateLookup(AppUpdateLookupStatus Status, AppUpdateRelease? Release = null, string? Detail = null);

/// <summary>Source of the latest release information (in production: the public GitHub API).</summary>
public interface IAppUpdateReleaseSource
{
    Task<AppUpdateLookup> GetLatestAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Client of the public GitHub Releases API (no key): <c>GET /repos/{owner}/{repo}/releases/latest</c>.
/// That API returns only the latest published non-pre-release; a tag with a suffix and a release marked as
/// pre-release/draft are also rejected. No network error escapes as an exception.
/// </summary>
public sealed class GitHubReleasesClient : IAppUpdateReleaseSource
{
    public const string DefaultApiBase = "https://api.github.com";
    public const string Repository = "DawidJankowski00/MusicSync";
    public const string ApkAssetName = "MusicSync.apk";
    public const string ChecksumsAssetName = "SHA256SUMS.txt";

    private readonly HttpClient _http;
    private readonly Uri _latestUrl;

    /// <param name="apiBase">
    /// API address; <see cref="DefaultApiBase"/> by default. Another address only in tests (fake release server).
    /// </param>
    public GitHubReleasesClient(HttpClient http, string? apiBase = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        var root = string.IsNullOrWhiteSpace(apiBase) ? DefaultApiBase : apiBase.Trim();
        _latestUrl = new Uri($"{root.TrimEnd('/')}/repos/{Repository}/releases/latest", UriKind.Absolute);
    }

    public async Task<AppUpdateLookup> GetLatestAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _latestUrl);
        // GitHub requires a User-Agent header; a generic client name, no user data.
        request.Headers.TryAddWithoutValidation("User-Agent", "MusicSync-Android");
        request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            return new AppUpdateLookup(AppUpdateLookupStatus.NetworkError, Detail: ex.Message);
        }

        using (response)
        {
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                return new AppUpdateLookup(AppUpdateLookupStatus.RateLimited, Detail: $"HTTP {(int)response.StatusCode}");
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new AppUpdateLookup(AppUpdateLookupStatus.NoRelease);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new AppUpdateLookup(AppUpdateLookupStatus.NetworkError, Detail: $"HTTP {(int)response.StatusCode}");
            }

            string json;
            try
            {
                json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
            {
                return new AppUpdateLookup(AppUpdateLookupStatus.NetworkError, Detail: ex.Message);
            }

            return ParseLatest(json);
        }
    }

    /// <summary>A <c>releases/latest</c> answer → the release with both files, or the reason there is none.</summary>
    public static AppUpdateLookup ParseLatest(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            return new AppUpdateLookup(AppUpdateLookupStatus.InvalidRelease, Detail: ex.Message);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new AppUpdateLookup(AppUpdateLookupStatus.InvalidRelease, Detail: "The response is not a JSON object.");
            }

            if (GetBool(root, "draft") || GetBool(root, "prerelease"))
            {
                return new AppUpdateLookup(AppUpdateLookupStatus.NoRelease);
            }

            var tag = GetString(root, "tag_name");
            if (!AppVersion.TryParse(tag, out var version, out var isPrerelease))
            {
                return new AppUpdateLookup(AppUpdateLookupStatus.InvalidRelease, Detail: $"Tag \"{tag}\" is not in the vMAJOR.MINOR.PATCH form.");
            }

            if (isPrerelease)
            {
                return new AppUpdateLookup(AppUpdateLookupStatus.NoRelease);
            }

            AppUpdateAsset? apk = null;
            AppUpdateAsset? checksums = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (TryReadAsset(asset) is not { } parsed)
                    {
                        continue;
                    }

                    if (string.Equals(parsed.Name, ApkAssetName, StringComparison.Ordinal))
                    {
                        apk = parsed;
                    }
                    else if (string.Equals(parsed.Name, ChecksumsAssetName, StringComparison.Ordinal))
                    {
                        checksums = parsed;
                    }
                }
            }

            if (apk is null || checksums is null)
            {
                return new AppUpdateLookup(
                    AppUpdateLookupStatus.InvalidRelease,
                    Detail: $"Release {tag} does not have the {ApkAssetName} and {ChecksumsAssetName} files.");
            }

            return new AppUpdateLookup(AppUpdateLookupStatus.Found, new AppUpdateRelease(tag!, version, apk, checksums));
        }
    }

    private static AppUpdateAsset? TryReadAsset(JsonElement asset)
    {
        if (asset.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var name = GetString(asset, "name");
        var url = GetString(asset, "browser_download_url");
        var size = asset.TryGetProperty("size", out var sizeElement) && sizeElement.TryGetInt64(out var value) ? value : -1;
        if (string.IsNullOrEmpty(name) || size <= 0 ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return null;
        }

        return new AppUpdateAsset(name, size, uri);
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool GetBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
