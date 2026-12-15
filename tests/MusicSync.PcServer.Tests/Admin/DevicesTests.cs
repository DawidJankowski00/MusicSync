using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Endpoints.Admin;
using MusicSync.PcServer.Tests.Auth;

namespace MusicSync.PcServer.Tests.Admin;

/// <summary>Paired phones page: add with a QR code shown once, rename, remove with confirmation, owner login required.</summary>
public sealed partial class DevicesTests : IDisposable
{
    private const string Password = "correct horse battery";
    private const string LanUrl = "http://192.168.1.20:5222";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-admin-devices-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Without_signing_in_the_page_redirects_and_nothing_can_be_added()
    {
        using var factory = CreateFactory();
        using var client = CreateClient(factory);
        var registry = factory.Services.GetRequiredService<DeviceRegistry>();

        using (var page = await client.GetAsync(DevicesEndpoints.Path))
        {
            Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
            Assert.Equal(AdminAuth.PathPrefix, page.Headers.Location?.OriginalString);
        }

        var token = (await GetAsync(client, AdminAuth.PathPrefix)).Token;
        using var add = await PostAsync(client, DevicesEndpoints.Path + "/add", token, ("name", "Intruder"), ("url", LanUrl));
        Assert.Equal(HttpStatusCode.BadRequest, add.StatusCode);

        using var phoneKey = CreateClient(factory);
        phoneKey.DefaultRequestHeaders.Add(ApiKeyMiddleware.HeaderName, MusicSyncServerFactory.TestApiKey);
        using var withKey = await phoneKey.GetAsync(DevicesEndpoints.Path);
        Assert.Equal(HttpStatusCode.Redirect, withKey.StatusCode);
        Assert.Single(registry.List());
    }

    [Fact]
    public async Task Adding_a_phone_shows_the_qr_code_and_key_once_and_the_key_opens_the_api()
    {
        using var factory = CreateFactory();
        using var client = await SignedInClientAsync(factory);
        var list = await GetAsync(client, DevicesEndpoints.Path);

        using var added = await PostAsync(client, DevicesEndpoints.Path + "/add", list.Token, ("name", "Mum's phone"), ("url", LanUrl + "/"));
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var html = await added.Content.ReadAsStringAsync();
        var key = KeyPattern().Match(html).Groups["key"].Value;

        Assert.Contains("<svg", html, StringComparison.Ordinal);
        Assert.Contains("Mum&#39;s phone", html, StringComparison.Ordinal);
        Assert.Matches("^[A-Z2-9]{24}$", key);
        Assert.Equal("Mum's phone", Assert.Single(factory.Services.GetRequiredService<DeviceRegistry>().List(), d => !d.IsPrimary).Name);
        Assert.Equal(HttpStatusCode.OK, await ApiStatusAsync(factory, key));
        Assert.DoesNotContain(key, (await GetAsync(client, DevicesEndpoints.Path)).Html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://8.8.8.8:5222")]
    [InlineData("https://192.168.1.20:5222")]
    [InlineData("http://192.168.1.20")]
    [InlineData("http://192.168.1.20:5222/api")]
    [InlineData("http://myserver.local:5222")]
    [InlineData("")]
    public async Task An_address_the_phone_would_refuse_adds_no_phone(string url)
    {
        using var factory = CreateFactory();
        using var client = await SignedInClientAsync(factory);
        var list = await GetAsync(client, DevicesEndpoints.Path);

        using var response = await PostAsync(client, DevicesEndpoints.Path + "/add", list.Token, ("name", "Kid"), ("url", url));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Single(factory.Services.GetRequiredService<DeviceRegistry>().List());
    }

    [Fact]
    public async Task Renaming_changes_the_name_including_the_first_phone()
    {
        using var factory = CreateFactory();
        using var client = await SignedInClientAsync(factory);
        var registry = factory.Services.GetRequiredService<DeviceRegistry>();
        var kid = registry.Add("Kid");
        var list = await GetAsync(client, DevicesEndpoints.Path);

        using (var renamed = await PostAsync(client, $"{DevicesEndpoints.Path}/{kid.Device.Id}/rename", list.Token, ("name", "Anna")))
        {
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        }

        using (var primary = await PostAsync(client, $"{DevicesEndpoints.Path}/{DeviceRegistry.PrimaryDeviceId}/rename", list.Token, ("name", "Dad")))
        {
            Assert.Equal(HttpStatusCode.OK, primary.StatusCode);
        }

        using (var missing = await PostAsync(client, $"{DevicesEndpoints.Path}/nope/rename", list.Token, ("name", "X")))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        Assert.Equal(["Dad", "Anna"], registry.List().Select(d => d.Name));
    }

    [Fact]
    public async Task Removing_asks_first_then_the_removed_key_gets_401_while_the_others_keep_working()
    {
        using var factory = CreateFactory();
        using var client = await SignedInClientAsync(factory);
        var registry = factory.Services.GetRequiredService<DeviceRegistry>();
        var mum = registry.Add("Mum");
        var kid = registry.Add("Kid");

        var confirm = await GetAsync(client, $"{DevicesEndpoints.Path}/{mum.Device.Id}/remove");
        Assert.Contains($"action=\"{DevicesEndpoints.Path}/{mum.Device.Id}/remove\"", confirm.Html, StringComparison.Ordinal);
        Assert.Equal(3, registry.List().Count);

        using (var removed = await PostAsync(client, $"{DevicesEndpoints.Path}/{mum.Device.Id}/remove", confirm.Token))
        {
            Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await ApiStatusAsync(factory, mum.ApiKey));
        Assert.Equal(HttpStatusCode.OK, await ApiStatusAsync(factory, kid.ApiKey));
        Assert.Equal(HttpStatusCode.OK, await ApiStatusAsync(factory, MusicSyncServerFactory.TestApiKey));
    }

    [Fact]
    public async Task The_first_phone_and_forms_without_the_token_cannot_be_removed()
    {
        using var factory = CreateFactory();
        using var client = await SignedInClientAsync(factory);
        var registry = factory.Services.GetRequiredService<DeviceRegistry>();
        var kid = registry.Add("Kid");
        var token = (await GetAsync(client, DevicesEndpoints.Path)).Token;

        using (var primary = await PostAsync(client, $"{DevicesEndpoints.Path}/{DeviceRegistry.PrimaryDeviceId}/remove", token))
        {
            Assert.Equal(HttpStatusCode.NotFound, primary.StatusCode);
        }

        using (var noToken = await PostAsync(client, $"{DevicesEndpoints.Path}/{kid.Device.Id}/remove", token: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        }

        Assert.Equal(2, registry.List().Count);
        Assert.Equal(HttpStatusCode.OK, await ApiStatusAsync(factory, kid.ApiKey));
    }

    [Fact]
    public void The_pairing_code_has_the_format_the_phone_reads()
    {
        Assert.Equal(
            "musicsync://pair?url=http%3A%2F%2F192.168.1.20%3A5222&key=ABC23",
            DevicesPairing.BuildUri(DevicesPairing.NormalizeServerUrl(" http://192.168.1.20:5222/ ")!, "ABC23"));
        Assert.Equal("http://100.100.1.2:8080", DevicesPairing.NormalizeServerUrl("http://100.100.1.2:8080"));
        Assert.Equal("http://172.20.0.1:5222", DevicesPairing.NormalizeServerUrl("HTTP://172.20.0.1:5222"));
        Assert.Null(DevicesPairing.NormalizeServerUrl("http://172.32.0.1:5222"));
    }

    [Fact]
    public void The_suggested_address_is_the_one_the_page_was_opened_with_else_a_private_address_of_this_machine()
    {
        var lan = new DefaultHttpContext();
        lan.Request.Host = new HostString("192.168.1.20", 8080);
        Assert.Equal("http://192.168.1.20:8080", DevicesPairing.SuggestServerUrl(lan.Request, 5222, () => []));

        var local = new DefaultHttpContext();
        local.Request.Host = new HostString("localhost", 5222);
        IPAddress[] machine = [IPAddress.Loopback, IPAddress.Parse("8.8.8.8"), IPAddress.Parse("10.0.0.5")];
        Assert.Equal("http://10.0.0.5:5222", DevicesPairing.SuggestServerUrl(local.Request, 5222, () => machine));
        Assert.Equal(string.Empty, DevicesPairing.SuggestServerUrl(local.Request, 5222, () => [IPAddress.Loopback]));
    }

    private MusicSyncServerFactory CreateFactory() => new(extraSettings: new Dictionary<string, string?>
    {
        ["Server:AdminFile"] = Path.Combine(_tempDir, AdminPasswordStore.FileName),
        ["Server:AdminResetFile"] = Path.Combine(_tempDir, AdminAuth.ResetFileName),
        ["Server:AdminPasswordIterations"] = "1000",
        ["Server:DevicesFile"] = Path.Combine(_tempDir, "devices.json")
    });

    private static async Task<HttpClient> SignedInClientAsync(MusicSyncServerFactory factory)
    {
        factory.Services.GetRequiredService<AdminPasswordStore>().SetPassword(Password);
        var client = CreateClient(factory);
        using var login = await PostAsync(client, AdminAuth.PathPrefix + "/login", (await GetAsync(client, AdminAuth.PathPrefix)).Token, ("password", Password));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        return client;
    }

    private static async Task<HttpStatusCode> ApiStatusAsync(MusicSyncServerFactory factory, string key)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/tools/update/status");
        request.Headers.Add(ApiKeyMiddleware.HeaderName, key);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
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

    [GeneratedRegex("<code>(?<key>[^<]+)</code>")]
    private static partial Regex KeyPattern();
}
