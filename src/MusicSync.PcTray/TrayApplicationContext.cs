using System.Diagnostics;
using Microsoft.Extensions.Logging;
using MusicSync.PcTray.Hosting;
using MusicSync.PcTray.Resources;
using MusicSync.PcTray.Updates;

namespace MusicSync.PcTray;

/// <summary>
/// System tray icon with menu: Configuration, Restart server, Update to X.Y.Z (only when a newer version exists),
/// Start with Windows, Open logs folder, Exit.
/// Starts the server immediately on launch; status changes update the icon, tooltip, and balloon notifications.
/// </summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly ServerHostController _controller;
    private readonly AutostartManager _autostart;
    private readonly IConfigurationLauncher _configuration;
    private readonly string _logsDirectory;
    private readonly ILogger _logger;
    private readonly TrayIcons _icons = new();
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _autostartItem;
    private readonly ToolStripMenuItem _restartItem;
    private readonly ToolStripMenuItem _updateItem;
    private readonly UpdateCoordinator? _updates;
    private readonly InterruptionGuard _interruptions;
    private readonly Control _uiInvoker = new();
    private bool _configurationOpen;
    private bool _exiting;
    private bool _updateBalloonShown;

    public TrayApplicationContext(
        ServerHostController controller,
        AutostartManager autostart,
        IConfigurationLauncher configuration,
        string logsDirectory,
        ILogger logger,
        InterruptionGuard interruptions,
        UpdateCoordinator? updates = null)
    {
        _controller = controller;
        _autostart = autostart;
        _configuration = configuration;
        _logsDirectory = logsDirectory;
        _logger = logger;
        _updates = updates;
        _interruptions = interruptions;

        // Window handle used to marshal server thread events onto the UI thread.
        _uiInvoker.CreateControl();

        _restartItem = new ToolStripMenuItem(TrayStrings.Get("TrayMenu_Restart"), null, async (_, _) => await RestartAsync(InterruptionReason.Restart));
        _autostartItem = new ToolStripMenuItem(TrayStrings.Get("TrayMenu_Autostart"), null, (_, _) => ToggleAutostart())
        {
            CheckOnClick = false
        };

        _updateItem = new ToolStripMenuItem(string.Empty, null, async (_, _) => await InstallUpdateAsync()) { Visible = false };

        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem(TrayStrings.Get("TrayMenu_Configuration"), null, (_, _) => OpenConfiguration()) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(_restartItem);
        menu.Items.Add(_updateItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_autostartItem);
        menu.Items.Add(new ToolStripMenuItem(TrayStrings.Get("TrayMenu_OpenLogs"), null, (_, _) => OpenLogsFolder()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem(TrayStrings.Get("TrayMenu_Exit"), null, async (_, _) => await ExitAsync()));
        menu.Opening += (_, _) => _autostartItem.Checked = SafeIsAutostartEnabled();

        _notifyIcon = new NotifyIcon
        {
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => OpenConfiguration();
        _notifyIcon.BalloonTipClicked += async (_, _) => await OnBalloonClickedAsync();
        _notifyIcon.BalloonTipClosed += (_, _) => _updateBalloonShown = false;

        _controller.StatusChanged += OnStatusChanged;
        ApplyStatus(_controller.Status);

        if (_updates is not null)
        {
            _updates.StateChanged += OnUpdateStateChanged;
            _updates.UpdateFound += OnUpdateFound;
            _updates.InstallerStarted += OnInstallerStarted;
            ApplyUpdateState(_updates.State);
        }
    }

    /// <summary>After a silent update the installer starts the app with <c>--updated</c>: say which version runs now.</summary>
    public void ShowUpdatedNotice(ReleaseVersion version) => RunOnUi(() =>
        _notifyIcon.ShowBalloonTip(
            5000,
            TrayStrings.Get("TrayUpdatedTitle"),
            TrayStrings.Format("TrayUpdatedText", version),
            ToolTipIcon.Info));

    /// <summary>Starts the server after showing the tray icon (without blocking the UI thread).</summary>
    public async Task StartServerAsync()
    {
        try
        {
            await _controller.StartAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error starting server.");
        }
    }

    /// <summary>Second instance requested surfacing: show balloon notification and Configuration.</summary>
    public void ShowFromSecondInstance() => RunOnUi(() =>
    {
        _notifyIcon.ShowBalloonTip(
            5000,
            TrayStrings.Get("TraySecondInstanceTitle"),
            TrayStrings.Get("TraySecondInstanceText"),
            ToolTipIcon.Info);
        OpenConfiguration();
    });

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _controller.StatusChanged -= OnStatusChanged;
            if (_updates is not null)
            {
                _updates.StateChanged -= OnUpdateStateChanged;
                _updates.UpdateFound -= OnUpdateFound;
                _updates.InstallerStarted -= OnInstallerStarted;
            }

            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _icons.Dispose();
            _uiInvoker.Dispose();
        }

        base.Dispose(disposing);
    }

    private void OnStatusChanged(ServerHostStatus status) => RunOnUi(() => ApplyStatus(status));

    private void OnUpdateStateChanged(UpdateState state) => RunOnUi(() => ApplyUpdateState(state));

    private void ApplyUpdateState(UpdateState state)
    {
        if (_exiting)
        {
            return;
        }

        var presentation = UpdatePresenter.Present(state);
        _updateItem.Visible = presentation.MenuItemText is not null;
        _updateItem.Text = presentation.MenuItemText ?? string.Empty;
        _updateItem.Enabled = presentation.CanInstall;

        // A failed download or install is reported once in a balloon; the window shows it as well.
        if (state.Activity == UpdateActivity.Idle && (state.DownloadFailure is not null || state.InstallFailure is not null))
        {
            _updateBalloonShown = false;
            _notifyIcon.ShowBalloonTip(8000, TrayStrings.Get("TrayUpdateFailedTitle"), presentation.StatusText, ToolTipIcon.Warning);
        }
    }

    private void OnUpdateFound(ServerRelease release) => RunOnUi(() =>
    {
        if (_exiting)
        {
            return;
        }

        _updateBalloonShown = true;
        _notifyIcon.ShowBalloonTip(
            10000,
            TrayStrings.Format("TrayUpdateAvailableTitle", release.Version),
            TrayStrings.Format("TrayUpdateAvailableText", release.Version),
            ToolTipIcon.Info);
    });

    private async Task OnBalloonClickedAsync()
    {
        if (_updateBalloonShown)
        {
            _updateBalloonShown = false;
            await InstallUpdateAsync();
        }
    }

    private async Task InstallUpdateAsync()
    {
        if (_updates is null)
        {
            return;
        }

        try
        {
            await _updates.InstallAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error installing the update.");
        }
    }

    /// <summary>The installer runs and replaces the program files: stop the server and close the app.</summary>
    private void OnInstallerStarted()
    {
        _logger.LogInformation("Update installer started; closing MusicSync Server.");

        // Posted, so a configuration window that started the install closes first.
        if (!_uiInvoker.IsDisposed)
        {
            try
            {
                _uiInvoker.BeginInvoke(async () => await ExitAsync());
            }
            catch (InvalidOperationException)
            {
                // Application is shutting down.
            }
        }
    }

    private void ApplyStatus(ServerHostStatus status)
    {
        if (_exiting)
        {
            return;
        }

        var presentation = TrayStatusPresenter.Present(status);
        _notifyIcon.Icon = _icons.Get(presentation.Icon);
        _notifyIcon.Text = presentation.Tooltip;
        _restartItem.Enabled = status.State != ServerHostState.Starting;

        if (presentation.BalloonTitle is not null)
        {
            _notifyIcon.ShowBalloonTip(
                8000,
                presentation.BalloonTitle,
                presentation.BalloonText ?? string.Empty,
                status.State == ServerHostState.Failed ? ToolTipIcon.Error : ToolTipIcon.Warning);
        }

        if (presentation.OpenConfiguration)
        {
            OpenConfiguration();
        }
    }

    private void OpenConfiguration()
    {
        // Allow only one Configuration window at a time even if triggered back-to-back.
        if (_configurationOpen)
        {
            return;
        }

        _configurationOpen = true;
        try
        {
            if (_configuration.Show(owner: null))
            {
                _ = RestartAsync(InterruptionReason.SettingsSaved);
            }
        }
        finally
        {
            _configurationOpen = false;
        }
    }

    private async Task RestartAsync(InterruptionReason reason)
    {
        try
        {
            await _interruptions.RestartAsync(_controller, reason);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error restarting server.");
        }
    }

    private void ToggleAutostart()
    {
        try
        {
            var enable = !_autostart.IsEnabled;
            _autostart.Set(enable);
            _autostartItem.Checked = _autostart.IsEnabled;
            _logger.LogInformation("Start with Windows: {State}.", enable ? "enabled" : "disabled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not change Start with Windows.");
            _notifyIcon.ShowBalloonTip(
                5000,
                TrayStrings.Get("AppName"),
                TrayStrings.Format("TrayAutostartError", ex.Message),
                ToolTipIcon.Error);
        }
    }

    private bool SafeIsAutostartEnabled()
    {
        try
        {
            return _autostart.IsEnabled;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read Start with Windows setting.");
            return false;
        }
    }

    private void OpenLogsFolder()
    {
        Directory.CreateDirectory(_logsDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_logsDirectory}\"") { UseShellExecute = true })?.Dispose();
    }

    private async Task ExitAsync()
    {
        _exiting = true;
        _notifyIcon.Visible = false;
        try
        {
            await _controller.StopAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Stopping the server during shutdown failed.");
        }

        ExitThread();
    }

    private void RunOnUi(Action action)
    {
        if (_uiInvoker.IsDisposed)
        {
            return;
        }

        if (_uiInvoker.InvokeRequired)
        {
            try
            {
                _uiInvoker.BeginInvoke(action);
            }
            catch (InvalidOperationException)
            {
                // Application is shutting down.
            }
        }
        else
        {
            action();
        }
    }
}
