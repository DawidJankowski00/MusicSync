using System.Globalization;
using System.Resources;

namespace MusicSync.PcTray.Resources;

/// <summary>
/// Zlokalizowane napisy interfejsu zasobnika i okna konfiguracji (domyślnie angielski,
/// polski na polskim Windows według <see cref="CultureInfo.CurrentUICulture"/>).
/// </summary>
internal static class TrayStrings
{
    internal static ResourceManager ResourceManager { get; } =
        new("MusicSync.PcTray.Resources.TrayStrings", typeof(TrayStrings).Assembly);

    public static string Get(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return ResourceManager.GetString(key, CultureInfo.CurrentUICulture)
            ?? throw new MissingManifestResourceException($"Missing tray localization key '{key}'.");
    }

    public static string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);
}
