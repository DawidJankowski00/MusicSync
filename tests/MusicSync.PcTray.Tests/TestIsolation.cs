using System.Runtime.CompilerServices;
using MusicSync.PcServer.Configuration;

namespace MusicSync.PcTray.Tests;

/// <summary>
/// Reguła 5: testy nie czytają prawdziwego %APPDATA%\MusicSync i nie otwierają gniazda UDP 5223
/// na wszystkich kartach sieciowych. Każdy przebieg dostaje pusty folder tymczasowy oraz
/// <c>Server__Discovery__Enabled=false</c>, nawet gdyby któryś test zapomniał o izolacji.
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
                // Sprzątanie przy zamykaniu procesu testów jest najlepszą próbą.
            }
        };
    }
}

/// <summary>Folder tymczasowy usuwany po teście.</summary>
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

/// <summary>Tymczasowo ustawia <see cref="System.Globalization.CultureInfo.CurrentUICulture"/> w zakresie jednego testu.</summary>
internal sealed class UiCultureScope : IDisposable
{
    private readonly System.Globalization.CultureInfo _previous;

    public UiCultureScope(string cultureName)
    {
        _previous = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(cultureName);
    }

    public void Dispose() => System.Globalization.CultureInfo.CurrentUICulture = _previous;
}
