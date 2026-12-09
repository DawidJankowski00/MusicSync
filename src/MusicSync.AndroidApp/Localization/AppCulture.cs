using System.Globalization;

namespace MusicSync.AndroidApp.Localization;

/// <summary>
/// Chooses the language of the app's texts from the system language: Polish on a Polish system,
/// English (the neutral language of Resources/Strings) everywhere else.
/// </summary>
public static class AppCulture
{
    public static readonly CultureInfo English = CultureInfo.GetCultureInfo("en");
    public static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl");

    public static IReadOnlyList<CultureInfo> Supported { get; } = [English, Polish];

    /// <summary>The UI language for a given system language.</summary>
    public static CultureInfo Select(CultureInfo systemCulture)
    {
        ArgumentNullException.ThrowIfNull(systemCulture);
        return string.Equals(systemCulture.TwoLetterISOLanguageName, "pl", StringComparison.OrdinalIgnoreCase)
            ? Polish
            : English;
    }

    /// <summary>
    /// Sets the UI language for this thread and for every thread started later (workers, services),
    /// so all texts of one process come in the same language. Number and date formats keep the system culture.
    /// </summary>
    public static CultureInfo Apply(CultureInfo systemCulture)
    {
        var selected = Select(systemCulture);
        CultureInfo.DefaultThreadCurrentUICulture = selected;
        CultureInfo.CurrentUICulture = selected;
        return selected;
    }
}
