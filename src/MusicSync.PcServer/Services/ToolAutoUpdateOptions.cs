using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Settings of the automatic CLI tools update (section <c>Tools:AutoUpdate</c>).
/// Once a day, the first attempt 5 minutes after the server starts; on by default only on Windows.
/// The shipped <c>appsettings.json</c> must not set <c>Enabled</c>, or it would override that default.
/// </summary>
public sealed class ToolAutoUpdateOptions
{
    public const string SectionName = "Tools:AutoUpdate";

    /// <summary>
    /// Whether the server updates yt-dlp and spotDL by itself. A manual <c>POST /api/tools/update</c> works on Windows
    /// always, and on Linux only when this is on (<see cref="ToolUpdatePolicy"/>).
    /// On by default only on Windows; on Linux the tools belong to the system or the container image, which is
    /// updated instead.
    /// </summary>
    public bool Enabled { get; set; } = OperatingSystem.IsWindows();

    /// <summary>Gap between automatic update attempts (1440 minutes = 24 h by default).</summary>
    public double IntervalMinutes { get; set; } = 24 * 60;

    /// <summary>Delay of the first attempt after the server starts (5 minutes by default), so the start is not blocked.</summary>
    public double StartupDelayMinutes { get; set; } = 5;

    public TimeSpan Interval => TimeSpan.FromMinutes(IntervalMinutes);

    public TimeSpan StartupDelay => TimeSpan.FromMinutes(StartupDelayMinutes);
}

/// <summary>Registers the schedule options together with the validation run when the host starts.</summary>
public static class ToolAutoUpdateOptionsRegistration
{
    /// <param name="isWindows">The operating system check; tests replace it to see both systems' defaults.</param>
    public static IServiceCollection AddToolAutoUpdateOptions(
        this IServiceCollection services,
        IConfiguration configuration,
        Func<bool>? isWindows = null)
    {
        isWindows ??= OperatingSystem.IsWindows;
        services
            .AddOptions<ToolAutoUpdateOptions>()
            // The system default first; any Tools:AutoUpdate:Enabled the owner sets (file or environment) wins.
            .Configure(o => o.Enabled = isWindows())
            .Bind(configuration.GetSection(ToolAutoUpdateOptions.SectionName))
            .Validate(
                o => double.IsFinite(o.IntervalMinutes) && o.IntervalMinutes > 0,
                "Tools:AutoUpdate:IntervalMinutes must be a positive number (1440 = 24 h by default).")
            .Validate(
                o => double.IsFinite(o.StartupDelayMinutes) && o.StartupDelayMinutes >= 0,
                "Tools:AutoUpdate:StartupDelayMinutes cannot be negative.")
            .ValidateOnStart();

        return services;
    }
}
