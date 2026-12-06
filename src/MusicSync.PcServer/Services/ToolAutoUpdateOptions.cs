using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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

/// <summary>Rejestracja opcji harmonogramu razem z walidacją wykonywaną przy starcie hosta.</summary>
public static class ToolAutoUpdateOptionsRegistration
{
    public static IServiceCollection AddToolAutoUpdateOptions(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services
            .AddOptions<ToolAutoUpdateOptions>()
            .Bind(configuration.GetSection(ToolAutoUpdateOptions.SectionName))
            .Validate(
                o => double.IsFinite(o.IntervalMinutes) && o.IntervalMinutes > 0,
                "Tools:AutoUpdate:IntervalMinutes musi być liczbą dodatnią (domyślnie 1440 = 24 h).")
            .Validate(
                o => double.IsFinite(o.StartupDelayMinutes) && o.StartupDelayMinutes >= 0,
                "Tools:AutoUpdate:StartupDelayMinutes nie może być liczbą ujemną.")
            .ValidateOnStart();

        return services;
    }
}
