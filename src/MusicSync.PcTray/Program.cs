using Microsoft.Extensions.Logging;
using MusicSync.PcTray.Forms;
using MusicSync.PcTray.Hosting;

namespace MusicSync.PcTray;

/// <summary>
/// MusicSync Server: ikona w zasobniku, serwer PC w tym samym procesie (bez okna konsoli), log w
/// %LOCALAPPDATA%\MusicSync\logs. Argument <c>--autostart</c> oznacza start po zalogowaniu do Windows.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        using var instance = new SingleInstanceGuard();
        if (!instance.TryAcquire())
        {
            // Serwer już działa w tej sesji: pokazujemy działającą kopię zamiast drugiego serwera na tym samym porcie.
            instance.SignalExisting();
            return 0;
        }

        using var fileLog = new FileLoggerProvider(TrayPaths.LogsDirectory);
        var logger = fileLog.CreateLogger("MusicSync.PcTray");
        var startedByWindows = args.Contains(AutostartManager.AutostartArgument, StringComparer.OrdinalIgnoreCase);
        logger.LogInformation(
            "MusicSync Server {Version} uruchomiony{How}.",
            typeof(Program).Assembly.GetName().Version,
            startedByWindows ? " automatycznie po zalogowaniu" : string.Empty);

        Application.ThreadException += (_, e) => logger.LogError(e.Exception, "Nieobsłużony błąd w interfejsie.");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            logger.LogCritical(e.ExceptionObject as Exception, "Nieobsłużony błąd programu.");

        ApplicationConfiguration.Initialize();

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

        logger.LogInformation("MusicSync Server zamknięty.");
        return 0;
    }
}

/// <summary>Foldery programu w profilu użytkownika.</summary>
internal static class TrayPaths
{
    public static string LogsDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MusicSync",
        "logs");
}
