using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Services;
using MusicSync.PcServer.Tests.Auth;

namespace MusicSync.PcServer.Tests.Tools;

/// <summary>
/// Konfiguracja harmonogramu (sekcja <c>Tools:AutoUpdate</c>): wartości domyślne zgodne z opisem
/// oraz odrzucanie złych wartości przez walidatory zarejestrowane w prawdziwym <c>Program</c>.
/// Serwer startuje z poprawną konfiguracją (więc nie ma wyścigu <c>WebApplicationFactory</c> przy
/// nieudanym starcie), a test podmienia wartość w konfiguracji i tworzy opcje przez
/// <see cref="IOptionsFactory{TOptions}"/>, co uruchamia to samo bindowanie i te same walidatory.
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
    public void Invalid_interval_is_rejected_when_the_server_starts(string value)
    {
        var exception = CreateInvalidOptions("IntervalMinutes", value);

        Assert.Contains("Tools:AutoUpdate:IntervalMinutes", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("NaN")]
    public void Invalid_startup_delay_is_rejected_when_the_server_starts(string value)
    {
        var exception = CreateInvalidOptions("StartupDelayMinutes", value);

        Assert.Contains("Tools:AutoUpdate:StartupDelayMinutes", exception.Message, StringComparison.Ordinal);
    }

    private static OptionsValidationException CreateInvalidOptions(string key, string value)
    {
        using var factory = new MusicSyncServerFactory();
        var configuration = (IConfigurationRoot)factory.Services.GetRequiredService<IConfiguration>();
        configuration.Providers
            .OfType<MemoryConfigurationProvider>()
            .Last()
            .Set("Tools:AutoUpdate:" + key, value);

        var optionsFactory = factory.Services.GetRequiredService<IOptionsFactory<ToolAutoUpdateOptions>>();

        return Assert.Throws<OptionsValidationException>(
            () => optionsFactory.Create(Options.DefaultName));
    }
}
