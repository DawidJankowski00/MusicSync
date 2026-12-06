using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Tests.Tools;

/// <summary>
/// Konfiguracja harmonogramu (sekcja <c>Tools:AutoUpdate</c>): wartości domyślne zgodne z opisem
/// oraz odrzucanie złych wartości przy starcie hosta. Test używa tej samej rejestracji opcji co
/// <c>Program</c>, ale bez <c>WebApplicationFactory</c> — przy błędzie walidacji fabryka czasem
/// zastaje już zwolniony kontener i zgłasza <see cref="ObjectDisposedException"/> zamiast
/// <see cref="OptionsValidationException"/>.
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
        var exception = await StartHostAndCaptureFailureAsync("IntervalMinutes", value);

        Assert.Contains("Tools:AutoUpdate:IntervalMinutes", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("NaN")]
    public async Task Invalid_startup_delay_is_rejected_when_the_server_starts(string value)
    {
        var exception = await StartHostAndCaptureFailureAsync("StartupDelayMinutes", value);

        Assert.Contains("Tools:AutoUpdate:StartupDelayMinutes", exception.Message, StringComparison.Ordinal);
    }

    private static async Task<OptionsValidationException> StartHostAndCaptureFailureAsync(string key, string value)
    {
        using var host = new HostBuilder()
            .ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Tools:AutoUpdate:" + key] = value
                }))
            .ConfigureServices((context, services) =>
                services.AddToolAutoUpdateOptions(context.Configuration))
            .Build();

        return await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
    }
}
