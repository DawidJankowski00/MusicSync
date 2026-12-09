using Microsoft.Extensions.Configuration;
using MusicSync.PcServer.Configuration;

namespace MusicSync.PcServer.Auth;

/// <summary>Ładowanie lokalnej konfiguracji serwera.</summary>
public static class LocalSettingsConfiguration
{
    public const string LocalSettingsFileName = ServerPaths.LocalSettingsFileName;

    /// <summary>
    /// Dodaje pojedynczy plik <c>appsettings.Local.json</c> z najwyższym priorytetem (względem katalogu bazowego).
    /// </summary>
    public static IConfigurationBuilder AddLocalMusicSyncSettings(this IConfigurationBuilder builder, string? path = null) =>
        builder.AddJsonFile(path ?? LocalSettingsFileName, optional: true, reloadOnChange: false);

    /// <summary>
    /// Dodaje pliki lokalnych ustawień w kolejności rosnącego priorytetu:
    /// 1) katalog użytkownika (<c>%APPDATA%\MusicSync</c>),
    /// 2) katalog pliku wykonywalnego (<paramref name="exeDirectory"/>, gdy podany),
    /// 3) lokalny plik obok katalogu roboczego (<paramref name="localPath"/>, domyślnie <c>appsettings.Local.json</c>).
    /// Dzięki temu wersja przenośna zachowuje swój plik obok programu, a instalacja w Program Files
    /// korzysta z <c>%APPDATA%\MusicSync\appsettings.Local.json</c>.
    /// </summary>
    public static IConfigurationBuilder AddLocalMusicSyncSettings(
        this IConfigurationBuilder builder,
        string? localPath,
        string? userConfigDirectory,
        string? exeDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(userConfigDirectory))
        {
            builder.AddJsonFile(
                Path.Combine(userConfigDirectory, LocalSettingsFileName),
                optional: true,
                reloadOnChange: false);
        }

        if (!string.IsNullOrWhiteSpace(exeDirectory))
        {
            builder.AddJsonFile(
                Path.Combine(exeDirectory, LocalSettingsFileName),
                optional: true,
                reloadOnChange: false);
        }

        return builder.AddLocalMusicSyncSettings(localPath);
    }
}
