using System.Text.Json.Nodes;
using MusicSync.PcServer.Configuration;

namespace MusicSync.PcTray.Tests.Updates;

public sealed class ServerUpdateSettingsStoreTests : IDisposable
{
    private readonly TempDirectory _dir = new("musicsync-update-settings-");

    public void Dispose() => _dir.Dispose();

    private ServerSettingsStore Store => new(_dir.Combine("appsettings.Local.json"));

    [Fact]
    public void Automatic_checks_are_on_by_default()
    {
        Assert.True(Store.LoadUpdateSettings().AutoCheck);

        File.WriteAllText(Store.FilePath, """{ "Server": { "ApiKey": "KEY1" } }""");
        Assert.True(Store.LoadUpdateSettings().AutoCheck);
    }

    [Fact]
    public void Turning_checks_off_is_kept_and_leaves_other_settings_alone()
    {
        File.WriteAllText(Store.FilePath, """{ "Server": { "ApiKey": "KEY1", "Port": 5333 }, "SpotDl": { "Bitrate": "320k" } }""");

        Store.SaveUpdateSettings(new ServerUpdateSettings(AutoCheck: false));

        Assert.False(Store.LoadUpdateSettings().AutoCheck);
        var settings = Store.Load();
        Assert.Equal("KEY1", settings.ApiKey);
        Assert.Equal(5333, settings.Port);
        Assert.Equal("320k", JsonNode.Parse(File.ReadAllText(Store.FilePath))!["SpotDl"]!["Bitrate"]!.GetValue<string>());
    }

    [Fact]
    public void Saving_the_configuration_window_settings_does_not_reset_the_update_choice()
    {
        Store.SaveUpdateSettings(new ServerUpdateSettings(AutoCheck: false));

        Store.Save(new ServerSettings("NEW-KEY", 5444));

        Assert.False(Store.LoadUpdateSettings().AutoCheck);
        Assert.Equal("NEW-KEY", Store.Load().ApiKey);
    }

    [Fact]
    public void Invalid_json_is_reported_like_the_other_settings()
    {
        File.WriteAllText(Store.FilePath, "{ not json");

        Assert.Throws<InvalidDataException>(() => Store.LoadUpdateSettings());
    }
}
