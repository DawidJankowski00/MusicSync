using Microsoft.Extensions.Logging;
using MusicSync.PcTray.Forms;
using MusicSync.PcTray.Hosting;
using MusicSync.PcServer.Configuration;
using MusicSync.PcTray.Resources;
using MusicSync.PcTray.Updates;

namespace MusicSync.PcTray;

/// <summary>
/// MusicSync Server: system tray icon hosting the PC server in-process (no console window), logging to
/// %LOCALAPPDATA%\MusicSync\logs. The <c>--autostart</c> argument indicates startup on Windows sign-in;
/// <c>--updated</c> indicates a start by the installer after an in-app update. Both start quietly (no message boxes).
/// </summary>
internal static class Program
{
    /// <summary>Passed by the installer when it starts the app again after a silent update (see MusicSyncServer.iss).</summary>
    public const string UpdatedArgument = "--updated";

    [STAThread]
    private static int Main(string[] args)
    {
        // The elevated copy of the app that only changes the firewall rule: no tray icon, no second server.
        if (FirewallRule.TryRunElevated(args, Environment.ProcessPath, FirewallRule.RunNetsh, out var firewallExitCode))
        {
            return firewallExitCode;
        }

        var startedAfterUpdate = args.Contains(UpdatedArgument, StringComparer.OrdinalIgnoreCase);
        var startedByWindows = startedAfterUpdate || args.Contains(AutostartManager.AutostartArgument, StringComparer.OrdinalIgnoreCase);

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
        var currentVersion = ReleaseVersion.FromAssembly(typeof(Program).Assembly);
        logger.LogInformation(
            "MusicSync Server {Version} started{How}.",
            currentVersion,
            startedAfterUpdate ? " after an update" : startedByWindows ? " automatically at sign-in" : string.Empty);

        Application.ThreadException += (_, e) => logger.LogError(e.Exception, "Unhandled UI error.");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            logger.LogCritical(e.ExceptionObject as Exception, "Unhandled application error.");

        ApplicationConfiguration.Initialize();

        using var updateHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        using var updateStop = new CancellationTokenSource();
        try
        {
            var controller = new ServerHostController(new WebServerInstanceFactory(fileLog), logger);
            using var interruptionPrompt = new MessageBoxInterruptionPrompt();
            var interruptions = new InterruptionGuard(() => controller.ActiveJobCount, interruptionPrompt);
            var updates = CreateUpdates(updateHttp, currentVersion, logger, interruptions);
            var autostart = new AutostartManager(new RegistryRunKeyStore(), Environment.ProcessPath ?? Application.ExecutablePath);

            using var context = new TrayApplicationContext(
                controller,
                autostart,
                new ConfigurationWindowLauncher(controller, autostart, logger, updates: updates.Coordinator),
                TrayPaths.LogsDirectory,
                logger,
                interruptions,
                updates.Coordinator);

            instance.StartListening(context.ShowFromSecondInstance);
            _ = context.StartServerAsync();
            if (startedAfterUpdate)
            {
                context.ShowUpdatedNotice(currentVersion);
            }

            updates.Scheduler.Checked += result =>
            {
                logger.LogInformation("Update check: {Status} (running {Current}, latest {Latest}).", result.Status, result.Current, result.Release?.Version);
                updates.Coordinator.ReportCheck(result);
            };
            _ = Task.Run(() => updates.Scheduler.RunAsync(updateStop.Token));

            Application.Run(context);
            updateStop.Cancel();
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

    private static (UpdateCoordinator Coordinator, ServerUpdateScheduler Scheduler) CreateUpdates(
        HttpClient http,
        ReleaseVersion currentVersion,
        ILogger logger,
        InterruptionGuard interruptions)
    {
        var endpoint = UpdateEndpoint.FromEnvironment();
        if (endpoint.IsTest)
        {
            logger.LogWarning("Update checks use the test release server {ApiBase} ({Variable}).", endpoint.ApiBase, UpdateEndpoint.TestApiBaseVariable);
        }

        var checker = new ServerUpdateChecker(new GitHubServerReleaseClient(http, endpoint.ApiBase), currentVersion);
        var settingsStore = ServerSettingsStore.CreateDefault();
        var coordinator = new UpdateCoordinator(
            checker,
            new ServerUpdateDownloader(http, ServerUpdateDownloader.DefaultDirectory(), endpoint.TestOrigin),
            new UpdateInstaller(new ShellProcessStarter(), Path.Combine(TrayPaths.LogsDirectory, "update-setup.log")),
            settingsStore,
            interruptions);
        var scheduler = new ServerUpdateScheduler(checker, () => settingsStore.LoadUpdateSettings().AutoCheck);
        return (coordinator, scheduler);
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
