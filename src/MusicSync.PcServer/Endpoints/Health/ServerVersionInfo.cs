using System.Reflection;

namespace MusicSync.PcServer.Endpoints.Health;

/// <summary>Wersja serwera raportowana w <c>GET /api/health</c>.</summary>
public static class ServerVersionInfo
{
    /// <summary>Wersja bez doklejonego przez SDK numeru commita (<c>1.0.0+abcdef</c> podajemy jako <c>1.0.0</c>).</summary>
    public static string Current { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var assembly = typeof(ServerVersionInfo).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "unknown";

        var buildMetadataIndex = version.IndexOf('+', StringComparison.Ordinal);
        return buildMetadataIndex >= 0 ? version[..buildMetadataIndex] : version;
    }
}
