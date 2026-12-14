namespace MusicSync.PcServer.Configuration;

/// <summary>Local network answering settings (UDP discovery), editable from the GUI.</summary>
public sealed record ServerDiscoverySettings(
    bool Enabled = true,
    int Port = ServerPaths.DefaultDiscoveryPort);

/// <summary>
/// App update settings (<c>Server:Updates</c>), read and written separately from <see cref="ServerSettings"/>
/// so that saving the configuration window never resets them.
/// </summary>
public sealed record ServerUpdateSettings(bool AutoCheck = true);

/// <summary>Server settings saved by <see cref="ServerSettingsStore"/> in <c>appsettings.Local.json</c>.</summary>
public sealed record ServerSettings(
    string ApiKey = "",
    int Port = ServerPaths.DefaultPort,
    ServerDiscoverySettings? Discovery = null)
{
    public ServerDiscoverySettings Discovery { get; init; } = Discovery ?? new ServerDiscoverySettings();
}
