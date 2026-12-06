using System.Net;
using System.Text.Json;

namespace MusicSync.AndroidApp.Services;

/// <summary>Plik dołączony do wydania (asset GitHub Releases).</summary>
public sealed record AppUpdateAsset(string Name, long Size, Uri DownloadUrl);

/// <summary>Najnowsze stabilne wydanie z aplikacją: wersja z tagu, MusicSync.apk i SHA256SUMS.txt.</summary>
public sealed record AppUpdateRelease(string Tag, AppVersion Version, AppUpdateAsset Apk, AppUpdateAsset Checksums);

public enum AppUpdateLookupStatus
{
    /// <summary>Jest stabilne wydanie z MusicSync.apk i SHA256SUMS.txt.</summary>
    Found,

    /// <summary>Repozytorium nie ma jeszcze stabilnego wydania (404 albo tylko pre-release).</summary>
    NoRelease,

    /// <summary>Wydanie bez wymaganych plików albo z tagiem w złej postaci.</summary>
    InvalidRelease,

    /// <summary>Brak sieci, przekroczony czas albo błąd serwera.</summary>
    NetworkError,

    /// <summary>GitHub odrzucił zapytanie (limit zapytań bez klucza: 403/429).</summary>
    RateLimited
}

public sealed record AppUpdateLookup(AppUpdateLookupStatus Status, AppUpdateRelease? Release = null, string? Detail = null);

/// <summary>Źródło informacji o najnowszym wydaniu (na produkcji: publiczne API GitHub).</summary>
public interface IAppUpdateReleaseSource
{
    Task<AppUpdateLookup> GetLatestAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Klient publicznego API GitHub Releases (bez klucza): <c>GET /repos/{owner}/{repo}/releases/latest</c>.
/// To API zwraca tylko najnowsze opublikowane wydanie, które nie jest pre-release; dodatkowo odrzucany
/// jest tag z sufiksem i wydanie oznaczone jako pre-release/draft. Żaden błąd sieci nie wychodzi wyjątkiem.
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
    /// Adres API; domyślnie <see cref="DefaultApiBase"/>. Inny adres tylko w testach (fałszywy serwer wydań).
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
        // GitHub wymaga nagłówka User-Agent; ogólna nazwa klienta, bez danych użytkownika.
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

    /// <summary>Odpowiedź <c>releases/latest</c> → wydanie z oboma plikami albo powód, dla którego go nie ma.</summary>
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
                return new AppUpdateLookup(AppUpdateLookupStatus.InvalidRelease, Detail: "Odpowiedź nie jest obiektem.");
            }

            if (GetBool(root, "draft") || GetBool(root, "prerelease"))
            {
                return new AppUpdateLookup(AppUpdateLookupStatus.NoRelease);
            }

            var tag = GetString(root, "tag_name");
            if (!AppVersion.TryParse(tag, out var version, out var isPrerelease))
            {
                return new AppUpdateLookup(AppUpdateLookupStatus.InvalidRelease, Detail: $"Tag „{tag}” nie ma postaci vMAJOR.MINOR.PATCH.");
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
                    Detail: $"Wydanie {tag} nie ma plików {ApkAssetName} i {ChecksumsAssetName}.");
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
