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
    public void Defaults_are_enabled_with_a_daily_interval_and_a_startup_delay()
    {
        var options = new ToolAutoUpdateOptions();

        Assert.True(options.Enabled);
        Assert.Equal(TimeSpan.FromMinutes(24 * 60), options.Interval);
        Assert.Equal(TimeSpan.FromMinutes(5), options.StartupDelay);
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
