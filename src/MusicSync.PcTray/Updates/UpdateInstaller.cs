using System.ComponentModel;
using System.Diagnostics;

namespace MusicSync.PcTray.Updates;

/// <summary>Starts a process (behind an interface so tests can see the command line without running anything).</summary>
public interface IProcessStarter
{
    void Start(ProcessStartInfo startInfo);
}

public sealed class ShellProcessStarter : IProcessStarter
{
    public void Start(ProcessStartInfo startInfo) => Process.Start(startInfo)?.Dispose();
}

public enum InstallLaunchStatus
{
    /// <summary>The installer runs; the app must close now so its files can be replaced.</summary>
    Started,

    /// <summary>The user declined the Windows administrator prompt.</summary>
    Cancelled,

    Failed
}

public sealed record InstallLaunchResult(InstallLaunchStatus Status, string? Detail = null);

/// <summary>
/// Runs the verified MusicSync-Server-Setup.exe as a silent upgrade. <see cref="UpdateArgument"/> tells the installer
/// that this is an update from the app: it keeps the user's autostart choice and starts the app again when done.
/// </summary>
public sealed class UpdateInstaller
{
    /// <summary>Installer switch for an in-app update (read by MusicSyncServer.iss as <c>{param:UPDATE}</c>).</summary>
    public const string UpdateArgument = "/UPDATE=1";

    /// <summary>Win32 ERROR_CANCELLED: the user chose "No" in the administrator prompt.</summary>
    private const int ErrorCancelled = 1223;

    private readonly IProcessStarter _processes;
    private readonly string? _logFile;

    public UpdateInstaller(IProcessStarter processes, string? logFile = null)
    {
        _processes = processes ?? throw new ArgumentNullException(nameof(processes));
        _logFile = logFile;
    }

    public static ProcessStartInfo CreateStartInfo(string installerPath, string? logFile = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installerPath);

        var arguments = $"/SILENT /SUPPRESSMSGBOXES /NORESTART {UpdateArgument}";
        if (!string.IsNullOrWhiteSpace(logFile))
        {
            arguments += $" \"/LOG={logFile}\"";
        }

        return new ProcessStartInfo(installerPath, arguments)
        {
            // Shell execution, so Windows shows the administrator prompt the installer asks for.
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(installerPath) ?? string.Empty
        };
    }

    public InstallLaunchResult Launch(string installerPath)
    {
        if (string.IsNullOrWhiteSpace(installerPath) || !File.Exists(installerPath))
        {
            return new InstallLaunchResult(InstallLaunchStatus.Failed, $"Installer not found: {installerPath}");
        }

        try
        {
            _processes.Start(CreateStartInfo(installerPath, _logFile));
            return new InstallLaunchResult(InstallLaunchStatus.Started);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return new InstallLaunchResult(InstallLaunchStatus.Cancelled, ex.Message);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new InstallLaunchResult(InstallLaunchStatus.Failed, ex.Message);
        }
    }
}
