using System.Globalization;
using System.Resources;

namespace MusicSync.PcTray.Resources;

/// <summary>
/// Localized UI strings for the system tray and configuration window (English by default,
/// Polish on Polish Windows via <see cref="CultureInfo.CurrentUICulture"/>).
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
