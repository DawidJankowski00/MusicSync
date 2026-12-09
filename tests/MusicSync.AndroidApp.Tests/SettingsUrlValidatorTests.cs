using MusicSync.AndroidApp.Tests.Localization;
using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Tests;

public sealed class SettingsUrlValidatorTests
{
    [Theory]
    [InlineData("http://192.168.1.10:5000", "http://192.168.1.10:5000")]
    [InlineData("  http://192.168.1.10:5000/  ", "http://192.168.1.10:5000")]
    [InlineData("https://pc.tail1234.ts.net", "https://pc.tail1234.ts.net")]
    [InlineData("HTTP://LocalHost:5000", "http://localhost:5000")]
    [InlineData("http://localhost", "http://localhost")]
    [InlineData("http://[::1]:5000", "http://[::1]:5000")]
    public void Valid_address_is_normalized_without_trailing_slash(string input, string expected)
    {
        var ok = SettingsUrlValidator.TryNormalizeServerUrl(input, out var normalized, out var error);

        Assert.True(ok, error);
        Assert.Equal(expected, normalized);
        Assert.Empty(error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("192.168.1.10:5000")]
    [InlineData("ftp://192.168.1.10")]
    [InlineData("http://")]
    [InlineData("http://user:pass@192.168.1.10:5000")]
    [InlineData("http://192.168.1.10:5000/api")]
    [InlineData("http://192.168.1.10:5000/api/")]
    [InlineData("http://192.168.1.10:5000?key=1")]
    [InlineData("http://192.168.1.10:5000#frag")]
    [InlineData("http://192.168.1.10:99999")]
    public void Invalid_address_is_rejected(string? input)
    {
        var ok = SettingsUrlValidator.TryNormalizeServerUrl(input, out var normalized, out var error);

        Assert.False(ok);
        Assert.Empty(normalized);
        Assert.NotEmpty(error);
    }

    [Theory]
    [InlineData(null, "en-US", "Enter the PC server address, e.g. http://192.168.1.10:5222.")]
    [InlineData("   ", "en-US", "Enter the PC server address, e.g. http://192.168.1.10:5222.")]
    [InlineData(null, "pl-PL", "Podaj adres serwera PC, np. http://192.168.1.10:5222.")]
    [InlineData("   ", "de-DE", "Enter the PC server address, e.g. http://192.168.1.10:5222.")]
    public void Empty_address_explains_what_to_enter_in_the_app_language(string? input, string culture, string expectedMessage)
    {
        using var language = new UiCultureScope(culture);

        var ok = SettingsUrlValidator.TryNormalizeServerUrl(input, out _, out var error);

        Assert.False(ok);
        Assert.Equal(expectedMessage, error);
        Assert.Equal(SettingsUrlValidator.EmptyMessage, error);
    }

    [Theory]
    [InlineData("192.168.1.10:5000")]
    [InlineData("ftp://192.168.1.10")]
    [InlineData("http://")]
    public void Malformed_address_gets_the_format_message(string input)
    {
        var ok = SettingsUrlValidator.TryNormalizeServerUrl(input, out _, out var error);

        Assert.False(ok);
        Assert.Equal(SettingsUrlValidator.InvalidMessage, error);
    }

    [Theory]
    [InlineData("http://user:pass@192.168.1.10:5000")]
    [InlineData("http://192.168.1.10:5000/api")]
    [InlineData("http://192.168.1.10:5000?key=1")]
    [InlineData("http://192.168.1.10:5000#frag")]
    public void Address_with_path_or_credentials_explains_the_base_address_rule(string input)
    {
        var ok = SettingsUrlValidator.TryNormalizeServerUrl(input, out _, out var error);

        Assert.False(ok);
        Assert.Equal(SettingsUrlValidator.NotBaseAddressMessage, error);
    }
}
