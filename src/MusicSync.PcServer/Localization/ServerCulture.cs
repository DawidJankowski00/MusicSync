using System.Globalization;
using Microsoft.AspNetCore.Localization;

namespace MusicSync.PcServer.Localization;

/// <summary>
/// Language of the texts the server sends to the phone: Polish when the phone asks for Polish
/// (<c>Accept-Language: pl</c>), English otherwise. Log messages are always English and do not use this.
/// </summary>
public static class ServerCulture
{
    public static readonly CultureInfo English = CultureInfo.GetCultureInfo("en");
    public static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl");

    public static IReadOnlyList<CultureInfo> Supported { get; } = [English, Polish];

    /// <summary>The supported language closest to <paramref name="culture"/>; English when there is none.</summary>
    public static CultureInfo Select(CultureInfo? culture) =>
        culture is not null && string.Equals(culture.TwoLetterISOLanguageName, "pl", StringComparison.OrdinalIgnoreCase)
            ? Polish
            : English;

    /// <summary>The language of the current request (or of the work it started), as one of <see cref="Supported"/>.</summary>
    public static CultureInfo Current => Select(CultureInfo.CurrentUICulture);

    /// <summary>
    /// Request localization from <c>Accept-Language</c> only. Just the UI language changes per request;
    /// number and date formatting keep the culture the server started with.
    /// </summary>
    public static RequestLocalizationOptions CreateRequestLocalizationOptions()
    {
        var formatting = CultureInfo.CurrentCulture;
        var options = new RequestLocalizationOptions
        {
            DefaultRequestCulture = new RequestCulture(formatting, English),
            SupportedCultures = [formatting],
            SupportedUICultures = [English, Polish],
            FallBackToParentUICultures = true,
        };
        options.RequestCultureProviders = [new AcceptLanguageHeaderRequestCultureProvider()];
        return options;
    }

    /// <summary>
    /// Runs the following code with <paramref name="culture"/> as the UI language, for background work
    /// (download jobs, tool updates) that answers a phone request after the request has ended.
    /// Dispose to restore the previous language.
    /// </summary>
    public static IDisposable Use(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = culture;
        return new Restore(previous);
    }

    /// <summary>Fills the placeholders of a resource text.</summary>
    public static string Format(string format, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, format, args);

    private sealed class Restore(CultureInfo previous) : IDisposable
    {
        public void Dispose() => CultureInfo.CurrentUICulture = previous;
    }
}
