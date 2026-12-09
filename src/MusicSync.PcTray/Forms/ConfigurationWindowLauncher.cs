using Microsoft.Extensions.Logging;
using MusicSync.PcServer.Configuration;
using MusicSync.PcTray.Hosting;
using MusicSync.PcTray.ViewModels;

namespace MusicSync.PcTray.Forms;

/// <summary>Otwiera modalne okno „MusicSync — konfiguracja” po kliknięciu w zasobniku lub przy braku klucza.</summary>
internal sealed class ConfigurationWindowLauncher : IConfigurationLauncher
{
    private readonly ServerHostController _controller;
    private readonly AutostartManager _autostart;
    private readonly ILogger _logger;
    private readonly string? _userConfigDirectory;

    public ConfigurationWindowLauncher(
        ServerHostController controller,
        AutostartManager autostart,
        ILogger logger,
        string? userConfigDirectory = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _autostart = autostart ?? throw new ArgumentNullException(nameof(autostart));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _userConfigDirectory = userConfigDirectory;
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
            localOverrideFilePath: overrideFile);

        using var form = new ConfigurationForm(viewModel);
        var dialogResult = form.ShowDialog(owner);
        var restart = dialogResult == DialogResult.OK && form.NeedsServerRestart;
        if (restart)
        {
            _logger.LogInformation("Zapisano nową konfigurację serwera w oknie ustawień.");
        }

        return restart;
    }
}
