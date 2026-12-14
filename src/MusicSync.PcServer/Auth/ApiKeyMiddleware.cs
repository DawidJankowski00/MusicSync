using Microsoft.Extensions.Options;

namespace MusicSync.PcServer.Auth;

/// <summary>
/// Requires the <c>X-Api-Key</c> header of a paired device (<see cref="DeviceRegistry"/>) on every request except
/// <c>GET /api/health</c>. Keys are compared in constant time, so the response time does not reveal a key.
/// The matched device is put in <see cref="HttpContext.Items"/> under <see cref="DeviceItemKey"/>.
/// </summary>
public sealed class ApiKeyMiddleware
{
    public const string HeaderName = "X-Api-Key";
    public const string HealthPath = "/api/health";
    public const string DeviceItemKey = "MusicSync.Device";

    private readonly RequestDelegate _next;
    private readonly DeviceRegistry _devices;

    public ApiKeyMiddleware(RequestDelegate next, IOptions<ServerOptions> options, DeviceRegistry? devices = null)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        var serverOptions = options?.Value ?? throw new ArgumentNullException(nameof(options));
        // Without a registered registry (unit tests) only the configured key is accepted, as before.
        _devices = devices ?? new DeviceRegistry(serverOptions.ApiKey);
    }

    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (IsHealthRequest(context.Request))
        {
            return _next(context);
        }

        var providedApiKey = context.Request.Headers[HeaderName].ToString();
        if (_devices.Authenticate(providedApiKey) is { } device)
        {
            context.Items[DeviceItemKey] = device;
            return _next(context);
        }

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    }

    private static bool IsHealthRequest(HttpRequest request) =>
        HttpMethods.IsGet(request.Method) &&
        request.Path.Equals(HealthPath, StringComparison.OrdinalIgnoreCase);
}
