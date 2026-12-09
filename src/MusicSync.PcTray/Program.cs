using Microsoft.Extensions.Logging;
using MusicSync.PcTray.Forms;
using MusicSync.PcTray.Hosting;
using MusicSync.PcTray.Resources;

namespace MusicSync.PcTray;

/// <summary>
/// MusicSync Server: system tray icon hosting the PC server in-process (no console window), logging to
/// %LOCALAPPDATA%\MusicSync\logs. The <c>--autostart</c> argument indicates startup on Windows sign-in.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var startedByWindows = args.Contains(AutostartManager.AutostartArgument, StringComparer.OrdinalIgnoreCase);

        using var instance = new SingleInstanceGuard();
        if (!instance.TryAcquire())
        {
            // Another instance is already running in this session: ask it to surface instead of starting a second server on the same port.
            if (!instance.SignalExisting() && !startedByWindows)
            {
                ApplicationConfiguration.Initialize();
                MessageBox.Show(
                    TrayStrings.Get("AlreadyRunningMessage"),
                    TrayStrings.Get("AppName"),
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }

            return 0;
        }

        using var fileLog = new FileLoggerProvider(TrayPaths.LogsDirectory);
        var logger = fileLog.CreateLogger("MusicSync.PcTray");
        logger.LogInformation(
            "MusicSync Server {Version} started{How}.",
            typeof(Program).Assembly.GetName().Version,
            startedByWindows ? " automatically at sign-in" : string.Empty);

        Application.ThreadException += (_, e) => logger.LogError(e.Exception, "Unhandled UI error.");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            logger.LogCritical(e.ExceptionObject as Exception, "Unhandled application error.");

        ApplicationConfiguration.Initialize();

        try
        {
            var controller = new ServerHostController(new WebServerInstanceFactory(fileLog), logger);
            var autostart = new AutostartManager(new RegistryRunKeyStore(), Environment.ProcessPath ?? Application.ExecutablePath);

            using var context = new TrayApplicationContext(
                controller,
                autostart,
                new ConfigurationWindowLauncher(controller, autostart, logger),
                TrayPaths.LogsDirectory,
                logger);

            instance.StartListening(context.ShowFromSecondInstance);
            _ = context.StartServerAsync();

            Application.Run(context);
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "Fatal error starting MusicSync Server.");
            if (!startedByWindows)
            {
                MessageBox.Show(
                    TrayStrings.Format("StartupFailedMessage", ex.Message),
                    TrayStrings.Get("AppName"),
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }

            return 1;
        }

        logger.LogInformation("MusicSync Server exited.");
        return 0;
    }
}

/// <summary>Application folders under the user profile.</summary>
internal static class TrayPaths
{
    public static string LogsDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MusicSync",
        "logs");
}
