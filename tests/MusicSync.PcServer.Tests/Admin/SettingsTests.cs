using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Configuration;
using MusicSync.PcServer.Endpoints.Admin;
using MusicSync.PcServer.Tests.Auth;

namespace MusicSync.PcServer.Tests.Admin;

/// <summary>Status and settings pages: owner login, reading and saving the shared settings file, refused input.</summary>
public sealed partial class SettingsTests : IDisposable
{
    private const string Password = "correct horse battery";

    private const string InitialSettings = """
        {
          "Server": { "ApiKey": "TRAY-KEY-123", "Port": 5222, "Discovery": { "Enabled": true, "Port": 5223 } },
          "SpotifyDirect": { "ExecutablePath": "C:/zotify/zotify.exe" },
          "Tools": { "SearchPath": false }
        }
        """;

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-admin-settings-" + Guid.NewGuid().ToString("N"));

    public SettingsTests()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(SettingsFile, InitialSettings);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private string SettingsFile => Path.Combine(_tempDir, ServerPaths.LocalSettingsFileName);

    [Fact]
    public async Task Without_signing_in_the_pages_redirect_and_saving_is_refused()
    {
        using var factory = CreateFactory();
        using var client = CreateClient(factory);

        foreach (var path in new[] { SettingsEndpoints.Path, StatusEndpoints.Path })
        {
            using var page = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        }

        var token = (await GetAsync(client, AdminAuth.PathPrefix)).Token;
        using var save = await PostAsync(client, SettingsEndpoints.Path, token, ("port", "6000"));
        Assert.Equal(HttpStatusCode.BadRequest, save.StatusCode);
        Assert.Equal(5222, Store().Load().Port);
    }

    [Fact]
    public async Task The_page_shows_the_saved_settings()
    {
        using var factory = CreateFactory();
        using var client = await SignedInClientAsync(factory);

        var html = (await GetAsync(client, SettingsEndpoints.Path)).Html;

        Assert.Contains("name=\"port\" inputmode=\"numeric\" value=\"5222\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"discovery\" style=\"width:auto;margin:0\" checked", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Saving_changes_only_the_form_fields_and_keeps_the_key_and_other_sections()
    {
        using var factory = CreateFactory();
        using var client = await SignedInClientAsync(factory);
        var token = (await GetAsync(client, SettingsEndpoints.Path)).Token;

        // The tray app changes the key after the page was opened.
        Store().Save(Store().Load() with { ApiKey = "NEW-TRAY-KEY" });
        using var save = await PostAsync(client, SettingsEndpoints.Path, token, ("port", "6000"));

        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var saved = Store().Load();
        Assert.Equal(6000, saved.Port);
        Assert.False(saved.Discovery.Enabled);
        Assert.Equal(5223, saved.Discovery.Port);
        Assert.Equal("NEW-TRAY-KEY", saved.ApiKey);
        var root = JsonNode.Parse(File.ReadAllText(SettingsFile))!;
        Assert.Equal("C:/zotify/zotify.exe", root["SpotifyDirect"]!["ExecutablePath"]!.GetValue<string>());
        Assert.False(root["Tools"]!["SearchPath"]!.GetValue<bool>());
        Assert.Contains(AdminSettingsTexts.Get("RestartPending"), (await GetAsync(client, StatusEndpoints.Path)).Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Saving_never_writes_a_key_or_the_discovery_port_the_file_did_not_have()
    {
        // The key comes from elsewhere (e.g. Server__ApiKey in a container); an empty one in this file would hide it.
        File.WriteAllText(SettingsFile, """{ "Tools": { "SearchPath": true } }""");
        using var factory = CreateFactory();
        using var client = await SignedInClientAsync(factory);
        var token = (await GetAsync(client, SettingsEndpoints.Path)).Token;

        using var save = await PostAsync(client, SettingsEndpoints.Path, token, ("port", "6000"));

        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var server = JsonNode.Parse(File.ReadAllText(SettingsFile))!["Server"]!.AsObject();
        Assert.False(server.ContainsKey("ApiKey"), server.ToJsonString());
        Assert.Equal(6000, server["Port"]!.GetValue<int>());
        var discovery = server["Discovery"]!.AsObject();
        Assert.False(discovery["Enabled"]!.GetValue<bool>());
        Assert.False(discovery.ContainsKey("Port"), discovery.ToJsonString());
    }

    [Fact]
    public void The_edited_file_itself_is_not_reported_as_overriding_it()
    {
        var other = Path.Combine(_tempDir, "program", ServerPaths.LocalSettingsFileName);

        Assert.Null(SettingsEndpoints.OverridingFile(SettingsFile, SettingsFile));
        Assert.Null(SettingsEndpoints.OverridingFile(SettingsFile, Path.Combine(_tempDir, ".", ServerPaths.LocalSettingsFileName)));
        Assert.Null(SettingsEndpoints.OverridingFile(SettingsFile, null));
        Assert.Equal(other, SettingsEndpoints.OverridingFile(SettingsFile, other));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("")]
    public async Task A_wrong_port_is_refused_and_nothing_is_saved(string port)
    {
        using var factory = CreateFactory();
        using var client = await SignedInClientAsync(factory);
        var before = File.ReadAllText(SettingsFile);
        var token = (await GetAsync(client, SettingsEndpoints.Path)).Token;

        using var save = await PostAsync(client, SettingsEndpoints.Path, token, ("port", port), ("discovery", "on"));

        Assert.Equal(HttpStatusCode.BadRequest, save.StatusCode);
        Assert.Equal(before, File.ReadAllText(SettingsFile));
    }

    [Fact]
    public async Task A_form_without_the_anti_forgery_token_is_refused()
    {
        using var factory = CreateFactory();
        using var client = await SignedInClientAsync(factory);
        await GetAsync(client, SettingsEndpoints.Path);

        using var save = await PostAsync(client, SettingsEndpoints.Path, token: null, ("port", "6000"));

        Assert.Equal(HttpStatusCode.BadRequest, save.StatusCode);
        Assert.Equal(5222, Store().Load().Port);
    }

    [Fact]
    public async Task On_windows_the_tools_update_and_app_update_check_are_saved_too()
    {
        using var factory = CreateFactory();
        using var client = await SignedInClientAsync(factory);
        var page = await GetAsync(client, SettingsEndpoints.Path);
        Assert.Equal(OperatingSystem.IsWindows(), page.Html.Contains("name=\"toolsAutoUpdate\"", StringComparison.Ordinal));

        using var save = await PostAsync(client, SettingsEndpoints.Path, page.Token, ("port", "5222"), ("discovery", "on"), ("appAutoCheck", "on"));

        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        if (OperatingSystem.IsWindows())
        {
            Assert.False(Store().LoadToolsAutoUpdate());
            Assert.True(Store().LoadUpdateSettings().AutoCheck);
        }
        else
        {
            Assert.Null(Store().LoadToolsAutoUpdate());
        }
    }

    [Fact]
    public async Task The_status_page_lists_the_version_tools_and_downloads()
    {
        // The test host runs with discovery off (DiscoveryTestHostIsolation), so the file matches what is running.
        Store().Save(Store().Load() with { Discovery = new ServerDiscoverySettings(Enabled: false) });
        using var factory = CreateFactory();
        using var client = await SignedInClientAsync(factory);

        var html = (await GetAsync(client, StatusEndpoints.Path)).Html;

        Assert.Contains("spotdl", html, StringComparison.Ordinal);
        Assert.Contains("yt-dlp", html, StringComparison.Ordinal);
        Assert.Contains("ffmpeg", html, StringComparison.Ordinal);
        Assert.Contains(WebUtility.HtmlEncode(AdminSettingsTexts.Format("JobsSummary", 0, 0, 0)), html, StringComparison.Ordinal);
        Assert.DoesNotContain(AdminSettingsTexts.Get("RestartPending"), html, StringComparison.Ordinal);
    }

    private ServerSettingsStore Store() => new(SettingsFile);

    private MusicSyncServerFactory CreateFactory() => new(extraSettings: new Dictionary<string, string?>
    {
        ["Server:AdminFile"] = Path.Combine(_tempDir, AdminPasswordStore.FileName),
        ["Server:AdminResetFile"] = Path.Combine(_tempDir, AdminAuth.ResetFileName),
        ["Server:AdminPasswordIterations"] = "1000",
        ["Server:DevicesFile"] = Path.Combine(_tempDir, "devices.json"),
        ["Server:SettingsFile"] = SettingsFile
    });

    private static async Task<HttpClient> SignedInClientAsync(MusicSyncServerFactory factory)
    {
        factory.Services.GetRequiredService<AdminPasswordStore>().SetPassword(Password);
        var client = CreateClient(factory);
        using var login = await PostAsync(client, AdminAuth.PathPrefix + "/login", (await GetAsync(client, AdminAuth.PathPrefix)).Token, ("password", Password));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        return client;
    }

    private static HttpClient CreateClient(MusicSyncServerFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    private static async Task<(string Html, string Token)> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        return (html, TokenPattern().Match(html).Groups["token"].Value);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string? token, params (string Name, string Value)[] fields)
    {
        var form = fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)).ToList();
        if (token is not null)
        {
            form.Add(new(AdminAuth.AntiforgeryFieldName, token));
        }

        return client.PostAsync(path, new FormUrlEncodedContent(form));
    }

    [GeneratedRegex("name=\"__csrf\" value=\"(?<token>[^\"]+)\"")]
    private static partial Regex TokenPattern();
}
