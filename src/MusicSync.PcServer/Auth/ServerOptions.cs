using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MusicSync.PcServer.Auth;

/// <summary>
/// Konfiguracja serwera PC (sekcja <c>Server</c> w appsettings.json i appsettings.Local.json).
/// </summary>
public sealed class ServerOptions
{
    public const string SectionName = "Server";

    public const string MissingApiKeyMessage =
        "No API key. Set Server:ApiKey in appsettings.Local.json on the PC - the server does not start without an X-Api-Key key.";

    /// <summary>Key required in the <c>X-Api-Key</c> header. An empty value means the server refuses to start.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// HTTP port of the server; null or 0 means the default Kestrel port. When set, the server listens
    /// on all interfaces, so the phone on the LAN can connect.
    /// </summary>
    public int? Port { get; set; }

    /// <summary>Working folder of download jobs (the server's temporary folder).</summary>
    public string WorkDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "downloads");

    /// <summary>Time limit in seconds for checking the tools in <c>GET /api/health</c>.</summary>
    public int EngineProbeTimeoutSeconds { get; set; } = 10;

    /// <summary>
    /// Obsolete flag from MS-02 — not used in production by <c>/api/health</c>
    /// (replaced by detecting <c>SpotifyDirect:ExecutablePath</c> and <c>SpotifyDirect:CredentialsPath</c>
    /// in <c>appsettings.Local.json</c> through <see cref="Providers.SpotifyDirectAvailability"/>).
    /// Kept only for older tests of the 3-argument probe constructor.
    /// </summary>
    public bool SpotifyDirectConfigured { get; set; }
}

/// <summary>Registers the server options together with the validation run when the host starts.</summary>
public static class ServerOptionsRegistration
{
    public static IServiceCollection AddMusicSyncServerOptions(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services
            .AddOptions<ServerOptions>()
            .Bind(configuration.GetSection(ServerOptions.SectionName))
            .Validate(o => !string.IsNullOrWhiteSpace(o.ApiKey), ServerOptions.MissingApiKeyMessage)
            .Validate(o => o.EngineProbeTimeoutSeconds > 0, "Server:EngineProbeTimeoutSeconds must be a positive number.")
            .ValidateOnStart();

        return services;
    }
}
