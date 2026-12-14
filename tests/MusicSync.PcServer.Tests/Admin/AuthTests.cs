using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Tests.Auth;

namespace MusicSync.PcServer.Tests.Admin;

/// <summary>Owner login of the web configuration: setup code, password, lockout, anti-forgery, separation from /api, reset.</summary>
public sealed partial class AuthTests : IDisposable
{
    private const string Password = "correct horse battery";
    private const string SignedInMarker = "action=\"/admin/logout\"";
    private const string LoginMarker = "action=\"/admin/login\"";
    private const string SetupMarker = "action=\"/admin/setup\"";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-admin-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task First_use_needs_the_setup_code_from_the_log_and_the_code_works_only_once()
    {
        using var factory = CreateFactory();
        using var client = CreateClient(factory);
        var setupCode = factory.Services.GetRequiredService<AdminSetupCode>();
        var store = factory.Services.GetRequiredService<AdminPasswordStore>();

        var page = await GetPageAsync(client);
        Assert.Contains(SetupMarker, page.Html, StringComparison.Ordinal);
        var code = setupCode.Current!;
        Assert.Equal(AdminSetupCode.Length, code.Length);

        using (var wrong = await PostAsync(client, "/admin/setup", page.Token, ("code", "WRONGCODE2"), ("password", Password), ("confirm", Password)))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        Assert.False(store.HasPassword);
        using (var differ = await PostAsync(client, "/admin/setup", page.Token, ("code", code), ("password", Password), ("confirm", Password + "x")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, differ.StatusCode);
        }

        using (var tooShort = await PostAsync(client, "/admin/setup", page.Token, ("code", code), ("password", "short"), ("confirm", "short")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);
        }

        using (var ok = await PostAsync(client, "/admin/setup", page.Token, ("code", code.ToLowerInvariant()), ("password", Password), ("confirm", Password)))
        {
            Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        }

        Assert.True(store.HasPassword);
        Assert.Null(setupCode.Current);
        Assert.DoesNotContain(Password, File.ReadAllText(store.FilePath), StringComparison.Ordinal);
        var signedIn = await GetPageAsync(client);
        Assert.Contains(SignedInMarker, signedIn.Html, StringComparison.Ordinal);

        using var again = await PostAsync(CreateClient(factory), "/admin/setup", (await GetPageAsync(CreateClient(factory))).Token,
            ("code", code), ("password", "another password"), ("confirm", "another password"));
        Assert.NotEqual(HttpStatusCode.Redirect, again.StatusCode);
        Assert.True(store.Verify(Password));
    }

    [Fact]
    public async Task Wrong_password_is_refused_and_repeated_failures_lock_out_even_the_right_password()
    {
        using var factory = CreateFactory();
        factory.Services.GetRequiredService<AdminPasswordStore>().SetPassword(Password);
        using var client = CreateClient(factory);
        var page = await GetPageAsync(client);
        Assert.Contains(LoginMarker, page.Html, StringComparison.Ordinal);

        for (var i = 0; i < AdminLoginThrottle.MaxFailuresPerClient; i++)
        {
            using var wrong = await PostAsync(client, "/admin/login", page.Token, ("password", "wrong password " + i));
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        using (var locked = await PostAsync(client, "/admin/login", page.Token, ("password", Password)))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        }

        Assert.DoesNotContain(SignedInMarker, (await GetPageAsync(client)).Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_right_password_signs_in_and_sign_out_ends_the_session()
    {
        using var factory = CreateFactory();
        factory.Services.GetRequiredService<AdminPasswordStore>().SetPassword(Password);
        using var client = CreateClient(factory);

        using (var ok = await PostAsync(client, "/admin/login", (await GetPageAsync(client)).Token, ("password", Password)))
        {
            Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        }

        var signedIn = await GetPageAsync(client);
        Assert.Contains(SignedInMarker, signedIn.Html, StringComparison.Ordinal);
        using (var logout = await PostAsync(client, "/admin/logout", signedIn.Token))
        {
            Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        }

        Assert.Contains(LoginMarker, (await GetPageAsync(client)).Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_form_without_the_anti_forgery_token_is_refused()
    {
        using var factory = CreateFactory();
        factory.Services.GetRequiredService<AdminPasswordStore>().SetPassword(Password);
        using var client = CreateClient(factory);
        await GetPageAsync(client); // the anti-forgery cookie is there, the form field is not

        using var response = await PostAsync(client, "/admin/login", token: null, ("password", Password));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain(SignedInMarker, (await GetPageAsync(client)).Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_admin_cookie_never_opens_the_api_and_a_phone_key_never_opens_admin()
    {
        using var factory = CreateFactory();
        factory.Services.GetRequiredService<AdminPasswordStore>().SetPassword(Password);
        using var client = CreateClient(factory);
        using var login = await PostAsync(client, "/admin/login", (await GetPageAsync(client)).Token, ("password", Password));
        var adminCookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(AdminAuth.CookieName + "=", StringComparison.Ordinal));
        Assert.Contains("path=/admin", adminCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", adminCookie, StringComparison.OrdinalIgnoreCase);

        using var api = new HttpRequestMessage(HttpMethod.Get, "/api/jobs");
        api.Headers.Add("Cookie", adminCookie.Split(';')[0]);
        using (var apiResponse = await CreateClient(factory).SendAsync(api))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, apiResponse.StatusCode);
        }

        using var phoneClient = CreateClient(factory);
        phoneClient.DefaultRequestHeaders.Add(ApiKeyMiddleware.HeaderName, MusicSyncServerFactory.TestApiKey);
        var adminWithKey = await GetPageAsync(phoneClient);
        Assert.DoesNotContain(SignedInMarker, adminWithKey.Html, StringComparison.Ordinal);
        Assert.Contains(LoginMarker, adminWithKey.Html, StringComparison.Ordinal);
        using var logoutWithKey = await phoneClient.PostAsync("/admin/logout", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, logoutWithKey.StatusCode);
    }

    [Fact]
    public async Task A_new_password_signs_out_older_sessions()
    {
        using var factory = CreateFactory();
        var store = factory.Services.GetRequiredService<AdminPasswordStore>();
        store.SetPassword(Password);
        using var client = CreateClient(factory);
        using (await PostAsync(client, "/admin/login", (await GetPageAsync(client)).Token, ("password", Password)))
        {
        }

        Assert.Contains(SignedInMarker, (await GetPageAsync(client)).Html, StringComparison.Ordinal);
        store.SetPassword("a different password");

        Assert.Contains(LoginMarker, (await GetPageAsync(client)).Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reset_file_in_the_config_folder_clears_the_password_at_start_and_is_deleted()
    {
        Directory.CreateDirectory(_tempDir);
        new AdminPasswordStore(AdminFile, iterations: 1000).SetPassword(Password);
        File.WriteAllText(ResetFile, string.Empty);

        using var factory = CreateFactory();
        using var client = CreateClient(factory);

        Assert.Contains(SetupMarker, (await GetPageAsync(client)).Html, StringComparison.Ordinal);
        Assert.False(factory.Services.GetRequiredService<AdminPasswordStore>().HasPassword);
        Assert.False(File.Exists(ResetFile));
        Assert.False(File.Exists(AdminFile));
        Assert.NotNull(factory.Services.GetRequiredService<AdminSetupCode>().Current);
    }

    [Fact]
    public void Failures_from_many_addresses_together_lock_out_every_login()
    {
        var throttle = new AdminLoginThrottle();
        for (var i = 0; i < AdminLoginThrottle.MaxFailuresOverall; i++)
        {
            throttle.RecordFailure("10.0.0." + i);
        }

        Assert.NotNull(throttle.LockedUntil("192.168.1.50"));
        Assert.Null(new AdminLoginThrottle().LockedUntil("10.0.0.1"));
    }

    private string AdminFile => Path.Combine(_tempDir, AdminPasswordStore.FileName);

    private string ResetFile => Path.Combine(_tempDir, AdminAuth.ResetFileName);

    private MusicSyncServerFactory CreateFactory() => new(extraSettings: new Dictionary<string, string?>
    {
        ["Server:AdminFile"] = AdminFile,
        ["Server:AdminResetFile"] = ResetFile,
        ["Server:AdminPasswordIterations"] = "1000"
    });

    private static HttpClient CreateClient(MusicSyncServerFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    private static async Task<(string Html, string Token)> GetPageAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/admin");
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
