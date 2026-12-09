using System.Globalization;

namespace MusicSync.AndroidApp.Localization;

/// <summary>Fills the placeholders ({0}, {1}) of a resource text in the current language.</summary>
public static class Text
{
    public static string Format(string format, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, format, args);
}
