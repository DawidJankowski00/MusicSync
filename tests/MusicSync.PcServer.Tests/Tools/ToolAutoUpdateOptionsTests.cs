using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Services;
using MusicSync.PcServer.Tests.Auth;

namespace MusicSync.PcServer.Tests.Tools;

/// <summary>
/// Konfiguracja harmonogramu (sekcja <c>Tools:AutoUpdate</c>): wartości domyślne zgodne z opisem
/// oraz odrzucanie złych wartości przez <c>ValidateOnStart</c> w prawdziwym starcie hosta
/// (<see cref="Program.BuildApp"/>) bez wyścigu <c>WebApplicationFactory</c>.
/// </summary>
public sealed class ToolAutoUpdateOptionsTests
{
    [Fact]
    public void Defaults_are_a_daily_interval_and_a_startup_delay_and_on_only_on_windows()
    {
        var options = new ToolAutoUpdateOptions();

        Assert.Equal(OperatingSystem.IsWindows(), options.Enabled);
        Assert.Equal(TimeSpan.FromMinutes(24 * 60), options.Interval);
        Assert.Equal(TimeSpan.FromMinutes(5), options.StartupDelay);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void The_shipped_appsettings_json_keeps_the_system_default(bool isWindows, bool expectedEnabled)
    {
        var options = Resolve(isWindows, ShippedAppSettings());

        Assert.Equal(expectedEnabled, options.Enabled);
        Assert.Equal(TimeSpan.FromHours(24), options.Interval);
        Assert.Equal(TimeSpan.FromMinutes(5), options.StartupDelay);
    }

    [Theory]
    [InlineData(true, "false", false)]
    [InlineData(false, "true", true)]
    public void An_explicit_owner_setting_wins_over_the_system_default(bool isWindows, string value, bool expectedEnabled)
    {
        var options = Resolve(
            isWindows,
            ShippedAppSettings().AddInMemoryCollection(new Dictionary<string, string?> { ["Tools:AutoUpdate:Enabled"] = value }));

        Assert.Equal(expectedEnabled, options.Enabled);
    }

    private static ToolAutoUpdateOptions Resolve(bool isWindows, IConfigurationBuilder configuration)
    {
        var services = new ServiceCollection();
        services.AddToolAutoUpdateOptions(configuration.Build(), () => isWindows);
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<ToolAutoUpdateOptions>>().Value;
    }

    /// <summary>The appsettings.json the server ships with (source file, not a copy).</summary>
    private static IConfigurationBuilder ShippedAppSettings()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MusicSync.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var path = Path.Combine(directory.FullName, "src", "MusicSync.PcServer", "appsettings.json");
        Assert.True(File.Exists(path), path);
        return new ConfigurationBuilder().AddJsonFile(path, optional: false);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("NaN")]
    public async Task Invalid_interval_is_rejected_when_the_server_starts(string value)
    {
        var exception = await AssertRejectedAsync("IntervalMinutes", value);

        Assert.Contains("Tools:AutoUpdate:IntervalMinutes", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("NaN")]
    public async Task Invalid_startup_delay_is_rejected_when_the_server_starts(string value)
    {
        var exception = await AssertRejectedAsync("StartupDelayMinutes", value);

        Assert.Contains("Tools:AutoUpdate:StartupDelayMinutes", exception.Message, StringComparison.Ordinal);
    }

    private static Task<Microsoft.Extensions.Options.OptionsValidationException> AssertRejectedAsync(string key, string value) =>
        MusicSyncServerFactory.AssertRejectedOnStartupAsync(
            new Dictionary<string, string?> { ["Tools:AutoUpdate:" + key] = value });
}
