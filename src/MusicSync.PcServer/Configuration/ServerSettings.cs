namespace MusicSync.PcServer.Configuration;

/// <summary>Ustawienia odpowiadania w sieci lokalnej (UDP discovery) edytowalne z GUI.</summary>
public sealed record ServerDiscoverySettings(
    bool Enabled = true,
    int Port = ServerPaths.DefaultDiscoveryPort);

/// <summary>Ustawienia serwera zapisywane przez <see cref="ServerSettingsStore"/> w <c>appsettings.Local.json</c>.</summary>
public sealed record ServerSettings(
    string ApiKey = "",
    int Port = ServerPaths.DefaultPort,
    ServerDiscoverySettings? Discovery = null)
{
    public ServerDiscoverySettings Discovery { get; init; } = Discovery ?? new ServerDiscoverySettings();
}
