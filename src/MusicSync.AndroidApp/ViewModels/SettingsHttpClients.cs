namespace MusicSync.AndroidApp.ViewModels;

/// <summary>
/// Fabryki klientów HTTP dla ekranu ustawień. Test połączenia ma krótki limit czasu, a aktualizacja
/// narzędzi osobny, kilkuminutowy: serwer wykonuje w żądaniu <c>yt-dlp -U</c> i
/// <c>pip install -U spotdl</c>, a domyślne 100 s HttpClient przerywało pip w połowie instalacji.
/// </summary>
public static class SettingsHttpClients
{
    /// <summary>Limit czasu <c>GET /api/health</c> — krótki, żeby błąd sieci był widoczny od razu.</summary>
    public static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Limit czasu <c>POST /api/tools/update</c> — aktualizacja pip/yt-dlp może trwać minuty.</summary>
    public static readonly TimeSpan ToolsUpdateTimeout = TimeSpan.FromMinutes(10);

    public static HttpClient CreateForHealth() => new() { Timeout = HealthTimeout };

    public static HttpClient CreateForToolsUpdate() => new() { Timeout = ToolsUpdateTimeout };
}
