using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Samodzielny spotDL dla Windows: pobranie pliku <c>spotdl-&lt;wersja&gt;-win32.exe</c> z najnowszego wydania
/// spotDL (suma SHA-256 z API GitHub) do <c>tools/spotdl.exe</c> i podmiana na nowszą wersję przy aktualizacji.
/// Użytkownik nie musi instalować Pythona ani pip.
/// </summary>
public sealed partial class ToolBootstrapper
{
    private const string SpotDlExecutableName = "spotdl.exe";

    /// <summary>Plik obok spotdl.exe z wersją pobranego wydania (np. 4.6.0) — porównywany przy aktualizacji.</summary>
    private const string SpotDlVersionMarkerName = "spotdl.version";

    private const string Sha256DigestPrefix = "sha256:";

    /// <summary>Pobiera spotDL, gdy go brak; każdy błąd sieci lub pliku kończy się czytelnym komunikatem, nie wyjątkiem.</summary>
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
            _logger.LogWarning(ex, "Nie udało się pobrać spotDL: {Message}", message);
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
                return new ToolCommandResult("spotdl", Succeeded: true, ExitCode: 0, $"spotDL jest aktualny ({FormatVersion(installed)}).");
            }

            await DownloadStandaloneSpotDlAsync(release, cancellationToken).ConfigureAwait(false);
            var output = installed is null
                ? $"Pobrano spotDL {FormatVersion(release.Version)}."
                : $"Zaktualizowano spotDL z {FormatVersion(installed)} do {FormatVersion(release.Version)}.";
            return new ToolCommandResult("spotdl", Succeeded: true, ExitCode: 0, output);
        }
        catch (Exception ex) when (IsSpotDlDownloadFailure(ex, cancellationToken))
        {
            var message = DescribeSpotDlDownloadFailure(ex);
            _logger.LogWarning(ex, "Aktualizacja spotDL nie powiodła się: {Message}", message);
            return new ToolCommandResult("spotdl", Succeeded: false, ExitCode: -1, Output: string.Empty, ErrorMessage: message);
        }
    }

    private async Task<SpotDlRelease> GetLatestSpotDlReleaseAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _options.SpotDlLatestReleaseApiUrl);
        // API GitHub odrzuca zapytania bez nagłówka User-Agent.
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
            throw new InvalidDataException("Odpowiedź GitHub nie zawiera listy plików wydania spotDL.");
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
                throw new InvalidDataException($"Plik '{name}' w wydaniu spotDL nie ma adresu pobierania.");
            }

            var digest = GetString(asset, "digest");
            if (digest is null || !digest.StartsWith(Sha256DigestPrefix, StringComparison.OrdinalIgnoreCase))
            {
                // Bez sumy z GitHub nie da się sprawdzić pliku, więc go nie pobieramy.
                throw new InvalidDataException($"Plik '{name}' w wydaniu spotDL nie ma sumy SHA-256.");
            }

            return new SpotDlRelease(name!, version, downloadUrl, digest[Sha256DigestPrefix.Length..]);
        }

        throw new InvalidDataException("W najnowszym wydaniu spotDL nie ma pliku dla Windows (spotdl-<wersja>-win32.exe).");
    }

    private async Task<ToolInfo> DownloadStandaloneSpotDlAsync(SpotDlRelease release, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Pobieranie spotDL {Version} ({Asset})...", FormatVersion(release.Version), release.AssetName);

        Directory.CreateDirectory(_options.ToolsDirectory);
        var tempPath = Path.Combine(_options.ToolsDirectory, $"spotdl.{Guid.NewGuid():N}.tmp");
        var finalPath = Path.GetFullPath(Path.Combine(_options.ToolsDirectory, SpotDlExecutableName));

        try
        {
            await DownloadToFileAsync(release.DownloadUrl, tempPath, cancellationToken).ConfigureAwait(false);
            await ToolChecksumVerifier.VerifyFileAsync(tempPath, release.Sha256, release.AssetName, cancellationToken)
                .ConfigureAwait(false);

            // Podmiana dopiero po sprawdzeniu sumy: zły plik nigdy nie trafia na miejsce działającego spotDL.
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

        _logger.LogInformation("spotDL {Version} zapisany w {Path}.", FormatVersion(release.Version), finalPath);

        var probed = await ProbeExecutableAsync("spotdl", finalPath, SpotDlVersionArgs, ToolSource.Downloaded, cancellationToken)
            .ConfigureAwait(false);

        return probed ?? new ToolInfo("spotdl", IsAvailable: true, finalPath, FormatVersion(release.Version), ToolSource.Downloaded);
    }

    /// <summary>Wersja z pliku znacznika (zapisanego przy pobraniu), a gdy go brak — z wyniku <c>spotdl --version</c>.</summary>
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
            // Nieczytelny znacznik: wersję ustali spotdl --version.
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

    /// <summary>Komunikat dla osoby bez wiedzy technicznej: co się stało i co zrobić.</summary>
    private static string DescribeSpotDlDownloadFailure(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } =>
            "Nie udało się pobrać spotDL: GitHub chwilowo ogranicza liczbę pobrań. " +
            "Spróbuj ponownie za godzinę (Aktualizuj narzędzia albo ponowne uruchomienie serwera).",
        HttpRequestException { StatusCode: null } or OperationCanceledException =>
            "Nie udało się pobrać spotDL: brak połączenia z internetem albo GitHub nie odpowiada. " +
            "Serwer spróbuje ponownie przy następnym uruchomieniu lub aktualizacji narzędzi.",
        HttpRequestException http =>
            $"Nie udało się pobrać spotDL: GitHub odpowiedział błędem {(int)http.StatusCode!.Value}. Spróbuj ponownie później.",
        ToolChecksumMismatchException =>
            "Pobrany plik spotDL był uszkodzony (niezgodna suma kontrolna) i został odrzucony. Spróbuj ponownie później.",
        InvalidDataException or JsonException =>
            $"Nie udało się pobrać spotDL: nieoczekiwana odpowiedź GitHub ({ex.Message}).",
        _ =>
            $"Nie udało się zapisać spotDL w folderze narzędzi (plik może być teraz używany przez pobieranie muzyki): {ex.Message}"
    };

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    [GeneratedRegex(@"\d+(?:\.\d+){1,3}", RegexOptions.CultureInvariant)]
    private static partial Regex VersionInTextRegex();

    private sealed record SpotDlRelease(string AssetName, Version Version, string DownloadUrl, string Sha256);
}
