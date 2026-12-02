namespace MusicSync.AndroidApp.ViewModels;

/// <summary>
/// Sprawdza i normalizuje adres serwera PC wpisany w ustawieniach.
/// Klient REST dokleja do adresu bazowego ścieżki <c>api/...</c>, dlatego przyjmujemy wyłącznie
/// sam adres http(s) z hostem i portem: bez ścieżki, zapytania, fragmentu i danych logowania.
/// </summary>
public static class SettingsUrlValidator
{
    public const string EmptyMessage = "Podaj adres serwera PC, np. http://192.168.1.10:5000.";

    public const string InvalidMessage =
        "Podaj poprawny adres http:// lub https://, np. http://192.168.1.10:5000.";

    public const string NotBaseAddressMessage =
        "Adres serwera nie może zawierać ścieżki, zapytania, fragmentu ani danych logowania — podaj sam http(s)://host:port.";

    /// <summary>
    /// Zwraca <c>true</c>, gdy adres jest poprawny; <paramref name="normalized"/> to adres bez
    /// końcowego ukośnika (np. <c>http://192.168.1.10:5000</c>), gotowy dla <c>SyncApiClient</c>.
    /// </summary>
    public static bool TryNormalizeServerUrl(string? input, out string normalized, out string error)
    {
        normalized = string.Empty;

        if (string.IsNullOrWhiteSpace(input))
        {
            error = EmptyMessage;
            return false;
        }

        var trimmed = input.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            error = InvalidMessage;
            return false;
        }

        // Adres bazowy z ścieżką (np. /api) łamie doklejanie endpointów w SyncApiClient,
        // a dane logowania w URL trafiłyby do logów i do historii przeglądarki.
        if (!string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            error = NotBaseAddressMessage;
            return false;
        }

        normalized = uri.GetLeftPart(UriPartial.Authority);
        error = string.Empty;
        return true;
    }
}
