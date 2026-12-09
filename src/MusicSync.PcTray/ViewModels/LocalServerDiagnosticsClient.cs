using System.Net.Http.Json;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

namespace MusicSync.PcTray.ViewModels;

/// <summary>Zapytania o stan narzędzi i zlecenie ich aktualizacji do lokalnie działającego serwera.</summary>
public interface IServerDiagnosticsClient
{
    Task<HealthResponse> GetHealthAsync(Uri baseUri, CancellationToken cancellationToken = default);

    Task<ToolUpdateStatus> StartToolUpdateAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken = default);

    Task<ToolUpdateStatus> GetToolUpdateStatusAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken = default);
}

/// <summary>Klient HTTP łączący się z działającym w tym samym procesie serwerem przez 127.0.0.1.</summary>
public sealed class LocalServerDiagnosticsClient : IServerDiagnosticsClient, IDisposable
{
    private readonly HttpClient _httpClient;

    public LocalServerDiagnosticsClient(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public async Task<HealthResponse> GetHealthAsync(Uri baseUri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        var url = new Uri(baseUri, "/api/health");
        var response = await _httpClient.GetFromJsonAsync<HealthResponse>(url, MusicSyncJson.Options, cancellationToken).ConfigureAwait(false);
        return response ?? throw new InvalidDataException("Serwer zwrócił pustą odpowiedź /api/health.");
    }

    public async Task<ToolUpdateStatus> StartToolUpdateAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, "/api/tools/update"));
        if (!string.IsNullOrEmpty(apiKey))
        {
            request.Headers.Add(ApiKeyMiddleware.HeaderName, apiKey);
        }

        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var status = await response.Content.ReadFromJsonAsync<ToolUpdateStatus>(MusicSyncJson.Options, cancellationToken).ConfigureAwait(false);
        return status ?? throw new InvalidDataException("Serwer zwrócił pusty stan aktualizacji narzędzi.");
    }

    public async Task<ToolUpdateStatus> GetToolUpdateStatusAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "/api/tools/update/status"));
        if (!string.IsNullOrEmpty(apiKey))
        {
            request.Headers.Add(ApiKeyMiddleware.HeaderName, apiKey);
        }

        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var status = await response.Content.ReadFromJsonAsync<ToolUpdateStatus>(MusicSyncJson.Options, cancellationToken).ConfigureAwait(false);
        return status ?? throw new InvalidDataException("Serwer zwrócił pusty stan aktualizacji narzędzi.");
    }

    /// <summary>Zamienia adres nasłuchiwania Kestrel (np. http://0.0.0.0:5222) na adres lokalny http://127.0.0.1:5222.</summary>
    public static Uri? TryBuildLoopbackBaseUri(IReadOnlyList<string>? addresses)
    {
        var first = addresses?.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(first))
        {
            return null;
        }

        var normalized = first
            .Replace("://+", "://127.0.0.1", StringComparison.Ordinal)
            .Replace("://*", "://127.0.0.1", StringComparison.Ordinal)
            .Replace("://0.0.0.0", "://127.0.0.1", StringComparison.Ordinal)
            .Replace("://[::]", "://127.0.0.1", StringComparison.Ordinal);

        return Uri.TryCreate(normalized, UriKind.Absolute, out var uri) && uri.Port > 0
            ? new Uri($"{uri.Scheme}://127.0.0.1:{uri.Port}/")
            : null;
    }

    public void Dispose() => _httpClient.Dispose();
}
