using System.Text.Json.Nodes;
using MusicSync.PcServer.Configuration;

namespace MusicSync.PcServer.Tests.Configuration;

public sealed class ServerSettingsStoreTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "musicsync-settings-store-" + Guid.NewGuid().ToString("N"));

    public ServerSettingsStoreTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void Load_returns_defaults_when_settings_file_does_not_exist()
    {
        var store = new ServerSettingsStore(Path.Combine(_tempRoot, "missing", "appsettings.Local.json"));

        var loaded = store.Load();

        Assert.Equal(string.Empty, loaded.ApiKey);
        Assert.Equal(ServerPaths.DefaultPort, loaded.Port);
        Assert.True(loaded.Discovery.Enabled);
        Assert.Equal(ServerPaths.DefaultDiscoveryPort, loaded.Discovery.Port);
    }

    [Fact]
    public void Save_and_load_roundtrip_creates_directory_and_leaves_no_temp_files()
    {
        var nestedDir = Path.Combine(_tempRoot, "nested", "MusicSync");
        var filePath = Path.Combine(nestedDir, ServerPaths.LocalSettingsFileName);
        var store = new ServerSettingsStore(filePath);

        var expected = new ServerSettings(
            "ABCD2345EFGH6789JKLMNPQR",
            5333,
            new ServerDiscoverySettings(Enabled: false, Port: 5999));

        store.Save(expected);

        Assert.True(File.Exists(filePath));
        Assert.Single(Directory.GetFiles(nestedDir));
        Assert.Equal(expected, store.Load());
    }

    [Fact]
    public void Save_preserves_unknown_sections_and_other_server_options()
    {
        var filePath = Path.Combine(_tempRoot, ServerPaths.LocalSettingsFileName);
        File.WriteAllText(
            filePath,
            """
            {
              "SpotifyDirect": {
                "ExecutablePath": "C:\\Tools\\zotify.exe",
                "CredentialsPath": "C:\\Secrets\\creds.json"
              },
              "Server": {
                "ApiKey": "OLD-KEY",
                "Port": 5222,
                "WorkDirectory": "D:\\MusicSync\\downloads",
                "EngineProbeTimeoutSeconds": 25,
                "Discovery": {
                  "Enabled": true,
                  "Port": 5223,
                  "CustomNote": "keep-me"
                }
              },
              "CustomSection": {
                "Flag": true
              }
            }
            """);

        var store = new ServerSettingsStore(filePath);
        store.Save(new ServerSettings(
            "NEWKEYABCDEFGHJKLMNPQRST",
            5444,
            new ServerDiscoverySettings(Enabled: false, Port: 5445)));

        var loaded = store.Load();
        Assert.Equal("NEWKEYABCDEFGHJKLMNPQRST", loaded.ApiKey);
        Assert.Equal(5444, loaded.Port);
        Assert.False(loaded.Discovery.Enabled);
        Assert.Equal(5445, loaded.Discovery.Port);

        var raw = JsonNode.Parse(File.ReadAllText(filePath))!.AsObject();
        Assert.Equal(@"C:\Tools\zotify.exe", raw["SpotifyDirect"]?["ExecutablePath"]?.GetValue<string>());
        Assert.Equal(@"C:\Secrets\creds.json", raw["SpotifyDirect"]?["CredentialsPath"]?.GetValue<string>());
        Assert.Equal(@"D:\MusicSync\downloads", raw["Server"]?["WorkDirectory"]?.GetValue<string>());
        Assert.Equal(25, raw["Server"]?["EngineProbeTimeoutSeconds"]?.GetValue<int>());
        Assert.Equal("keep-me", raw["Server"]?["Discovery"]?["CustomNote"]?.GetValue<string>());
        Assert.True(raw["CustomSection"]?["Flag"]?.GetValue<bool>());
    }

    [Theory]
    [InlineData(0, 5223)]
    [InlineData(65536, 5223)]
    [InlineData(5222, 0)]
    [InlineData(5222, 70000)]
    public void Save_rejects_invalid_ports_without_modifying_existing_file(int port, int discoveryPort)
    {
        var filePath = Path.Combine(_tempRoot, ServerPaths.LocalSettingsFileName);
        var originalContent = """{"Server":{"ApiKey":"KEEP","Port":5222}}""";
        File.WriteAllText(filePath, originalContent);

        var store = new ServerSettingsStore(filePath);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            store.Save(new ServerSettings("NEW", port, new ServerDiscoverySettings(true, discoveryPort))));
        Assert.Equal(originalContent, File.ReadAllText(filePath));
    }

    [Fact]
    public void Save_throws_on_corrupted_json_without_overwriting_file()
    {
        var filePath = Path.Combine(_tempRoot, ServerPaths.LocalSettingsFileName);
        var corrupted = "{ not valid json ";
        File.WriteAllText(filePath, corrupted);

        var store = new ServerSettingsStore(filePath);

        Assert.Throws<InvalidDataException>(() => store.Save(new ServerSettings("ABCD2345EFGH6789JKLMNPQR")));
        Assert.Equal(corrupted, File.ReadAllText(filePath));
    }

    [Theory]
    [InlineData("{ \"Server\": { \"ApiKey\": \"ABC\", }, oops")]
    [InlineData("[]")]
    public void Load_throws_invalid_data_exception_on_corrupted_json(string payload)
    {
        var filePath = Path.Combine(_tempRoot, ServerPaths.LocalSettingsFileName);
        File.WriteAllText(filePath, payload);

        var store = new ServerSettingsStore(filePath);

        Assert.Throws<InvalidDataException>(() => store.Load());
    }
}
