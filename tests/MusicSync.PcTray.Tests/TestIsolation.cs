using System.Globalization;
using System.Runtime.CompilerServices;
using MusicSync.PcServer.Configuration;

namespace MusicSync.PcTray.Tests;

/// <summary>
/// Rule 5: tests never read the real %APPDATA%\MusicSync or bind UDP 5223 across host adapters.
/// Sets empty temp config directory, disables discovery, and pins UI culture to en-US regardless of OS language.
/// </summary>
internal static class TestIsolation
{
    public const string DiscoveryEnabledEnvVar = "Server__Discovery__Enabled";

    public static string UserConfigDirectory { get; } = Path.Combine(
        Path.GetTempPath(),
        "musicsync-tray-tests-appdata-" + Guid.NewGuid().ToString("N"));

    [ModuleInitializer]
    internal static void Initialize()
    {
        var english = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.DefaultThreadCurrentUICulture = english;
        CultureInfo.CurrentUICulture = english;

        Directory.CreateDirectory(UserConfigDirectory);
        Environment.SetEnvironmentVariable(ServerPaths.ConfigDirectoryEnvVar, UserConfigDirectory);
        Environment.SetEnvironmentVariable(DiscoveryEnabledEnvVar, "false");
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(UserConfigDirectory, recursive: true);
            }
            catch
            {
                // Best-effort cleanup on test process exit.
            }
        };
    }
}

/// <summary>Temporary directory cleaned up after a test.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory(string prefix)
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Temporarily overrides <see cref="CultureInfo.CurrentUICulture"/> within a single test.</summary>
internal sealed class UiCultureScope : IDisposable
{
    private readonly CultureInfo _previous;

    public UiCultureScope(string cultureName)
    {
        _previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(cultureName);
    }

    public void Dispose() => CultureInfo.CurrentUICulture = _previous;
}
