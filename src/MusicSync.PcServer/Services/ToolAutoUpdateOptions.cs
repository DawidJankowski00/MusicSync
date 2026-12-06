namespace MusicSync.PcServer.Services;

/// <summary>
/// Ustawienia automatycznej aktualizacji narzędzi CLI (sekcja <c>Tools:AutoUpdate</c>).
/// Domyślnie włączona, raz na dobę, pierwsza próba 5 minut po starcie serwera.
/// </summary>
public sealed class ToolAutoUpdateOptions
{
    public const string SectionName = "Tools:AutoUpdate";

    /// <summary>Czy serwer sam aktualizuje yt-dlp i spotDL. Ręczne <c>POST /api/tools/update</c> działa zawsze.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Odstęp między automatycznymi próbami aktualizacji (domyślnie 1440 minut = 24 h).</summary>
    public double IntervalMinutes { get; set; } = 24 * 60;

    /// <summary>Opóźnienie pierwszej próby po starcie serwera (domyślnie 5 minut), żeby nie blokować startu.</summary>
    public double StartupDelayMinutes { get; set; } = 5;

    public TimeSpan Interval => TimeSpan.FromMinutes(IntervalMinutes);

    public TimeSpan StartupDelay => TimeSpan.FromMinutes(StartupDelayMinutes);
}
