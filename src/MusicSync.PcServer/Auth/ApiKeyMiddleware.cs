using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace MusicSync.PcServer.Auth;

/// <summary>
/// Wymaga poprawnego nagłówka <c>X-Api-Key</c> na każdym żądaniu poza <c>GET /api/health</c>.
/// Porównanie kluczy jest stałoczasowe, żeby nie dało się odgadnąć klucza przez pomiar czasu odpowiedzi.
/// </summary>
public sealed class ApiKeyMiddleware
{
    public const string HeaderName = "X-Api-Key";
    public const string HealthPath = "/api/health";

    private readonly RequestDelegate _next;
    private readonly ServerOptions _options;

    public ApiKeyMiddleware(RequestDelegate next, IOptions<ServerOptions> options)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
    }

    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (IsHealthRequest(context.Request) || IsAuthorized(context.Request, _options.ApiKey))
        {
            return _next(context);
        }

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    }

    private static bool IsHealthRequest(HttpRequest request) =>
        HttpMethods.IsGet(request.Method) &&
        request.Path.Equals(HealthPath, StringComparison.OrdinalIgnoreCase);

    private static bool IsAuthorized(HttpRequest request, string expectedApiKey)
    {
        if (string.IsNullOrWhiteSpace(expectedApiKey))
        {
            // Bez skonfigurowanego klucza serwer nie ma czego porównywać - odmawiamy zamiast wpuszczać wszystkich.
            return false;
        }

        var providedApiKey = request.Headers[HeaderName].ToString();
        if (providedApiKey.Length == 0)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(providedApiKey),
            Encoding.UTF8.GetBytes(expectedApiKey));
    }
}
