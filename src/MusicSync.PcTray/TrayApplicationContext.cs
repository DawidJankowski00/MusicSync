using System.Diagnostics;
using Microsoft.Extensions.Logging;
using MusicSync.PcTray.Hosting;
using MusicSync.PcTray.Resources;

namespace MusicSync.PcTray;

/// <summary>
/// System tray icon with menu: Configuration, Restart server, Start with Windows, Open logs folder, Exit.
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
    private readonly Control _uiInvoker = new();
    private bool _configurationOpen;
    private bool _exiting;

    public TrayApplicationContext(
        ServerHostController controller,
        AutostartManager autostart,
        IConfigurationLauncher configuration,
        string logsDirectory,
        ILogger logger)
    {
        _controller = controller;
        _autostart = autostart;
        _configuration = configuration;
        _logsDirectory = logsDirectory;
        _logger = logger;

        // Window handle used to marshal server thread events onto the UI thread.
        _uiInvoker.CreateControl();

        _restartItem = new ToolStripMenuItem(TrayStrings.Get("TrayMenu_Restart"), null, async (_, _) => await RestartAsync());
        _autostartItem = new ToolStripMenuItem(TrayStrings.Get("TrayMenu_Autostart"), null, (_, _) => ToggleAutostart())
        {
            CheckOnClick = false
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem(TrayStrings.Get("TrayMenu_Configuration"), null, (_, _) => OpenConfiguration()) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(_restartItem);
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

        _controller.StatusChanged += OnStatusChanged;
        ApplyStatus(_controller.Status);
    }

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
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _icons.Dispose();
            _uiInvoker.Dispose();
        }

        base.Dispose(disposing);
    }

    private void OnStatusChanged(ServerHostStatus status) => RunOnUi(() => ApplyStatus(status));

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
                _ = RestartAsync();
            }
        }
        finally
        {
            _configurationOpen = false;
        }
    }

    private async Task RestartAsync()
    {
        try
        {
            await _controller.RestartAsync();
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
