using Microsoft.Extensions.Logging;
using MusicSync.PcServer.Configuration;
using MusicSync.PcTray.Hosting;
using MusicSync.PcTray.Updates;
using MusicSync.PcTray.ViewModels;

namespace MusicSync.PcTray.Forms;

/// <summary>Opens the modal configuration window from the tray, or when the access key is missing.</summary>
internal sealed class ConfigurationWindowLauncher : IConfigurationLauncher
{
    private readonly ServerHostController _controller;
    private readonly AutostartManager _autostart;
    private readonly ILogger _logger;
    private readonly string? _userConfigDirectory;
    private readonly UpdateCoordinator? _updates;

    public ConfigurationWindowLauncher(
        ServerHostController controller,
        AutostartManager autostart,
        ILogger logger,
        string? userConfigDirectory = null,
        UpdateCoordinator? updates = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _autostart = autostart ?? throw new ArgumentNullException(nameof(autostart));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _userConfigDirectory = userConfigDirectory;
        _updates = updates;
    }

    public bool Show(IWin32Window? owner)
    {
        var settingsStore = ServerSettingsStore.CreateDefault(_userConfigDirectory);
        var overrideFile = ServerPaths.FindLocalOverrideSettingsFile(AppContext.BaseDirectory);
        var statusSource = new ServerHostControllerStatusSource(_controller);
        using var diagnosticsClient = new LocalServerDiagnosticsClient();
        using var viewModel = new ConfigurationViewModel(
            settingsStore,
            _autostart,
            statusSource,
            new SystemNetworkInterfaceProvider(),
            diagnosticsClient,
            localOverrideFilePath: overrideFile)
        {
            Firewall = new FirewallPortUpdater(
                new WindowsFirewallRuleReader(),
                new WaitingProcessStarter(),
                Environment.ProcessPath ?? Application.ExecutablePath)
        };

        using var form = new ConfigurationForm(viewModel, _updates);
        form.ShowDialog(owner);
        var restart = form.NeedsServerRestart;
        if (restart)
        {
            _logger.LogInformation("New server configuration saved in the configuration window.");
        }

        return restart;
    }
}
