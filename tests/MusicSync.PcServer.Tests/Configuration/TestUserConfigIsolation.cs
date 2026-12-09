using System.Runtime.CompilerServices;
using MusicSync.PcServer.Configuration;

namespace MusicSync.PcServer.Tests.Configuration;

/// <summary>
/// Izoluje cały zestaw testów <c>MusicSync.PcServer.Tests</c> od prawdziwego folderu
/// <c>%APPDATA%\MusicSync</c> właściciela (reguła 5): każdy przebieg testów dostaje świeży
/// katalog tymczasowy w <see cref="ServerPaths.ConfigDirectoryEnvVar"/>.
/// </summary>
internal static class TestUserConfigIsolation
{
    public static string IsolatedDirectory { get; } = Path.Combine(
        Path.GetTempPath(),
        "musicsync-pc-tests-appdata-" + Guid.NewGuid().ToString("N"));

    [ModuleInitializer]
    internal static void Initialize()
    {
        Directory.CreateDirectory(IsolatedDirectory);
        Environment.SetEnvironmentVariable(ServerPaths.ConfigDirectoryEnvVar, IsolatedDirectory);

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                if (Directory.Exists(IsolatedDirectory))
                {
                    Directory.Delete(IsolatedDirectory, recursive: true);
                }
            }
            catch
            {
                // Ignorujemy blokady przy zamykaniu procesu testowego.
            }
        };
    }
}
