using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Tests.Tools;

/// <summary>
/// Konfiguracja harmonogramu (sekcja <c>Tools:AutoUpdate</c>): wartości domyślne zgodne z opisem
/// oraz odrzucanie złych wartości przy starcie serwera.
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
        await using var factory = new InvalidToolAutoUpdateFactory("IntervalMinutes", value);

        var exception = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using var client = factory.CreateClient();
            await client.GetAsync("/api/health");
        });

        Assert.Contains("Tools:AutoUpdate:IntervalMinutes", exception.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("NaN")]
    public async Task Invalid_startup_delay_is_rejected_when_the_server_starts(string value)
    {
        await using var factory = new InvalidToolAutoUpdateFactory("StartupDelayMinutes", value);

        var exception = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using var client = factory.CreateClient();
            await client.GetAsync("/api/health");
        });

        Assert.Contains("Tools:AutoUpdate:StartupDelayMinutes", exception.ToString(), StringComparison.Ordinal);
    }

    private sealed class InvalidToolAutoUpdateFactory(string key, string value) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Server:ApiKey"] = "test-api-key-ms37",
                    ["Server:WorkDirectory"] = Path.GetTempPath(),
                    ["Tools:SearchPath"] = "false",
                    ["Tools:AutoUpdate:" + key] = value
                }));
        }
    }
}
