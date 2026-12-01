namespace MusicSync.PcServer.Auth;

/// <summary>
/// Konfiguracja serwera PC (sekcja <c>Server</c> w appsettings.json i appsettings.Local.json).
/// </summary>
public sealed class ServerOptions
{
    public const string SectionName = "Server";

    public const string MissingApiKeyMessage =
        "Brak klucza API. Ustaw Server:ApiKey w appsettings.Local.json na PC - serwer nie startuje bez klucza X-Api-Key.";

    /// <summary>Klucz wymagany w nagłówku <c>X-Api-Key</c>. Pusta wartość oznacza odmowę startu serwera.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Port HTTP serwera; null lub 0 oznacza domyślny port Kestrel. Gdy ustawiony, serwer nasłuchuje
    /// na wszystkich interfejsach, żeby telefon w sieci LAN mógł się połączyć.
    /// </summary>
    public int? Port { get; set; }

    /// <summary>Katalog roboczy zadań pobierania (folder tymczasowy serwera).</summary>
    public string WorkDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "downloads");

    /// <summary>Limit czasu w sekundach na sprawdzenie narzędzi przy <c>GET /api/health</c>.</summary>
    public int EngineProbeTimeoutSeconds { get; set; } = 10;

    /// <summary>
    /// Czy lokalna konfiguracja silnika Spotify Direct zawiera dane sesji. Na razie czytane z konfiguracji;
    /// pełne wykrywanie pliku sesji przyniesie MS-14.
    /// </summary>
    public bool SpotifyDirectConfigured { get; set; }
}
