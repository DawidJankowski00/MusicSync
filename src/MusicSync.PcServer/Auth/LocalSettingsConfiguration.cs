using Microsoft.Extensions.Configuration;

namespace MusicSync.PcServer.Auth;

/// <summary>Ładowanie lokalnej konfiguracji serwera.</summary>
public static class LocalSettingsConfiguration
{
    public const string LocalSettingsFileName = "appsettings.Local.json";

    /// <summary>
    /// Dodaje <c>appsettings.Local.json</c> z najwyższym priorytetem, tak jak appsettings.json.
    /// Plik jest opcjonalny (ignorowany w gicie) i zawiera sekrety: klucz API i dane silnika Spotify Direct.
    /// </summary>
    /// <param name="builder">Budowniczy konfiguracji.</param>
    /// <param name="path">Ścieżka pliku; domyślnie nazwa względna do katalogu bazowego konfiguracji.</param>
    public static IConfigurationBuilder AddLocalMusicSyncSettings(this IConfigurationBuilder builder, string? path = null) =>
        builder.AddJsonFile(path ?? LocalSettingsFileName, optional: true, reloadOnChange: false);
}
