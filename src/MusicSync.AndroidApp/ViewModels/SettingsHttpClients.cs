namespace MusicSync.AndroidApp.ViewModels;

/// <summary>
/// Fabryki klientów HTTP dla ekranu ustawień. Zarówno test połączenia (<c>GET /api/health</c>),
/// jak i zlecenie/odpytanie aktualizacji narzędzi (<c>POST /api/tools/update</c> zwracające
/// <c>202 Accepted</c> oraz <c>GET /api/tools/update/status</c>) używają krótkiego limitu czasu,
/// bo aktualizacja działa w tle na PC.
/// </summary>
public static class SettingsHttpClients
{
    /// <summary>Limit czasu <c>GET /api/health</c> — krótki, żeby błąd sieci był widoczny od razu.</summary>
    public static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Limit czasu żądań aktualizacji narzędzi (<c>POST /api/tools/update</c> i <c>GET /api/tools/update/status</c>).
    /// </summary>
    public static readonly TimeSpan ToolsUpdateTimeout = TimeSpan.FromSeconds(30);

    public static HttpClient CreateForHealth() => new() { Timeout = HealthTimeout };

    public static HttpClient CreateForToolsUpdate() => new() { Timeout = ToolsUpdateTimeout };
}
