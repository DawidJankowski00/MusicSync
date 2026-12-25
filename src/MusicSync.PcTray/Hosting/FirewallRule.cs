using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using MusicSync.PcTray.Resources;

namespace MusicSync.PcTray.Hosting;

/// <summary>
/// The inbound Windows Firewall rule for the server port: only this program, only the local network. Changing it needs
/// administrator rights, so the app starts itself once more with <see cref="Argument"/> and the Windows prompt.
/// The installer creates the same rule (MusicSyncServer.iss).
/// </summary>
public static class FirewallRule
{
    /// <summary>Command line of the elevated copy of the app: <c>--set-firewall-port 5333</c>.</summary>
    public const string Argument = "--set-firewall-port";

    public const string Name = "MusicSync Server (TCP)";

    /// <summary>The name used up to version 1.4.0, when the port was always 5222.</summary>
    public const string OldName = "MusicSync Server (TCP 5222)";

    /// <summary>The netsh commands, in order: remove the rules of both names, so that no duplicate stays, and add the new one.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> BuildCommands(int port, string programPath)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        ArgumentException.ThrowIfNullOrWhiteSpace(programPath);
        return
        [
            ["advfirewall", "firewall", "delete", "rule", $"name={OldName}"],
            ["advfirewall", "firewall", "delete", "rule", $"name={Name}"],
            [
                "advfirewall", "firewall", "add", "rule", $"name={Name}",
                "dir=in", "action=allow", $"program={programPath}", "enable=yes", "profile=private,public",
                "protocol=TCP", $"localport={port.ToString(CultureInfo.InvariantCulture)}", "remoteip=LocalSubnet",
                $"description={TrayStrings.Get("Firewall_RuleDescription")}"
            ]
        ];
    }

    /// <summary>
    /// The elevated copy of the app: true when the arguments ask for the rule, with the exit code (0 = the rule is set).
    /// </summary>
    public static bool TryRunElevated(string[] args, string? programPath, Func<IReadOnlyList<string>, int> runNetsh, out int exitCode)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(runNetsh);
        exitCode = 0;
        if (args.Length == 0 || !string.Equals(args[0], Argument, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        exitCode = 2;
        if (args.Length == 2 &&
            int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535 &&
            !string.IsNullOrWhiteSpace(programPath))
        {
            foreach (var command in BuildCommands(port, programPath))
            {
                // Deleting a rule that is not there gives an error; only the last command, adding the rule, counts.
                exitCode = runNetsh(command);
            }
        }

        return true;
    }

    /// <summary>Runs the real netsh from the Windows folder.</summary>
    public static int RunNetsh(IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("netsh did not start.");
        process.WaitForExit();
        return process.ExitCode;
    }
}

public enum FirewallPortState
{
    /// <summary>The rule lets phones in on this port.</summary>
    Open,

    /// <summary>The rule of this program is for another port.</summary>
    OtherPort,

    /// <summary>There is no active rule of this program (e.g. the app was not installed by Setup), or it cannot be read.</summary>
    Unknown
}

public enum FirewallUpdateStatus
{
    Updated,

    /// <summary>The user declined the Windows administrator prompt.</summary>
    Declined,

    Failed
}

/// <summary>Reads the current rule; reading needs no administrator rights.</summary>
public interface IFirewallRuleReader
{
    FirewallPortState GetState(int port, string programPath);
}

/// <summary>Starts a program and waits for its exit code (behind an interface, so tests never touch the real firewall).</summary>
public interface IWaitingProcessStarter
{
    int Run(ProcessStartInfo startInfo);
}

/// <summary>Asks Windows for administrator rights and moves the firewall rule to another port.</summary>
public sealed class FirewallPortUpdater(IFirewallRuleReader reader, IWaitingProcessStarter processes, string programPath)
{
    /// <summary>Win32 ERROR_CANCELLED: the user chose "No" in the administrator prompt.</summary>
    private const int ErrorCancelled = 1223;

    public FirewallPortState GetState(int port) => reader.GetState(port, programPath);

    public FirewallUpdateStatus Update(int port)
    {
        try
        {
            return processes.Run(CreateStartInfo(port, programPath)) == 0
                ? FirewallUpdateStatus.Updated
                : FirewallUpdateStatus.Failed;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return FirewallUpdateStatus.Declined;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return FirewallUpdateStatus.Failed;
        }
    }

    public static ProcessStartInfo CreateStartInfo(int port, string programPath) =>
        new(programPath, $"{FirewallRule.Argument} {port.ToString(CultureInfo.InvariantCulture)}")
        {
            // "runas" through the shell shows the Windows administrator prompt.
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(programPath) ?? string.Empty
        };
}

public sealed class WaitingProcessStarter : IWaitingProcessStarter
{
    public int Run(ProcessStartInfo startInfo)
    {
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("The process did not start.");
        process.WaitForExit();
        return process.ExitCode;
    }
}

/// <summary>Reads the rule through the Windows Firewall COM interface, whose values do not depend on the Windows language.</summary>
public sealed class WindowsFirewallRuleReader : IFirewallRuleReader
{
    public FirewallPortState GetState(int port, string programPath)
    {
        var result = FirewallPortState.Unknown;
        foreach (var name in new[] { FirewallRule.Name, FirewallRule.OldName })
        {
            var state = Read(name, port, programPath);
            if (state == FirewallPortState.Open)
            {
                return state;
            }

            result = state == FirewallPortState.OtherPort ? state : result;
        }

        return result;
    }

    private static FirewallPortState Read(string name, int port, string programPath)
    {
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type is null)
            {
                return FirewallPortState.Unknown;
            }

            dynamic policy = Activator.CreateInstance(type)!;
            dynamic rule = policy.Rules.Item(name);
            return Evaluate((bool)rule.Enabled, (string?)rule.ApplicationName, (string?)rule.LocalPorts, port, programPath);
        }
        catch (Exception)
        {
            // No rule with this name, or the firewall service of another program: nothing certain is known.
            return FirewallPortState.Unknown;
        }
    }

    internal static FirewallPortState Evaluate(bool enabled, string? application, string? localPorts, int port, string programPath)
    {
        if (!enabled || !string.Equals(application, programPath, StringComparison.OrdinalIgnoreCase) || localPorts is null)
        {
            return FirewallPortState.Unknown;
        }

        var ports = localPorts.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return ports.Contains("*") || ports.Contains(port.ToString(CultureInfo.InvariantCulture))
            ? FirewallPortState.Open
            : FirewallPortState.OtherPort;
    }
}
