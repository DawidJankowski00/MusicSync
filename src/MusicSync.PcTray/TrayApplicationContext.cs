using System.Diagnostics;
using Microsoft.Extensions.Logging;
using MusicSync.PcTray.Hosting;
using MusicSync.PcTray.Resources;

namespace MusicSync.PcTray;

/// <summary>
/// Ikona w zasobniku z menu: Konfiguracja, Uruchom ponownie serwer, Uruchamiaj z Windows, Folder logów, Zakończ.
/// Serwer startuje od razu po uruchomieniu programu; zmiany stanu zmieniają ikonę, podpis i pokazują dymek.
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

        // Uchwyt okna potrzebny do przełączania zdarzeń z wątków serwera na wątek interfejsu.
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

    /// <summary>Start serwera po pokazaniu ikony (bez blokowania wątku interfejsu).</summary>
    public async Task StartServerAsync()
    {
        try
        {
            await _controller.StartAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Nieoczekiwany błąd startu serwera.");
        }
    }

    /// <summary>Druga kopia programu poprosiła o pokazanie się: dymek i Konfiguracja.</summary>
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
        // Jedno okno naraz, nawet gdy dwa zdarzenia przyjdą tuż po sobie.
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
            _logger.LogError(ex, "Nieoczekiwany błąd ponownego uruchamiania serwera.");
        }
    }

    private void ToggleAutostart()
    {
        try
        {
            var enable = !_autostart.IsEnabled;
            _autostart.Set(enable);
            _autostartItem.Checked = _autostart.IsEnabled;
            _logger.LogInformation("Uruchamianie z Windows: {State}.", enable ? "włączone" : "wyłączone");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Nie udało się zmienić uruchamiania z Windows.");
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
            _logger.LogWarning(ex, "Nie udało się odczytać ustawienia uruchamiania z Windows.");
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
            _logger.LogWarning(ex, "Zatrzymanie serwera przy zamykaniu programu nie powiodło się.");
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
                // Program się zamyka.
            }
        }
        else
        {
            action();
        }
    }
}
