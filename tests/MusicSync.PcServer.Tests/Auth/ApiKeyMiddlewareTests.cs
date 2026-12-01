using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Auth;

namespace MusicSync.PcServer.Tests.Auth;

/// <summary>Middleware X-Api-Key: 401 bez klucza lub ze złym kluczem, przepuszcza tylko GET /api/health.</summary>
public sealed class ApiKeyMiddlewareTests
{
    private const string ExpectedKey = "secret-key-123";

    [Fact]
    public async Task Get_health_passes_without_api_key()
    {
        var result = await InvokeAsync(HttpMethods.Get, ApiKeyMiddleware.HealthPath);

        Assert.True(result.NextCalled);
        Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
    }

    [Fact]
    public async Task Health_with_other_method_requires_api_key()
    {
        var result = await InvokeAsync(HttpMethods.Post, ApiKeyMiddleware.HealthPath);

        Assert.False(result.NextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
    }

    [Fact]
    public async Task Request_without_api_key_returns_401()
    {
        var result = await InvokeAsync(HttpMethods.Get, "/api/jobs");

        Assert.False(result.NextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
    }

    [Fact]
    public async Task Request_with_wrong_api_key_returns_401()
    {
        var result = await InvokeAsync(HttpMethods.Get, "/api/jobs", ("X-Api-Key", "wrong-key"));

        Assert.False(result.NextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
    }

    [Fact]
    public async Task Request_with_same_length_but_different_api_key_returns_401()
    {
        var result = await InvokeAsync(HttpMethods.Get, "/api/jobs", ("X-Api-Key", "secret-key-124"));

        Assert.False(result.NextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
    }

    [Fact]
    public async Task Api_key_comparison_is_case_sensitive()
    {
        var result = await InvokeAsync(HttpMethods.Get, "/api/jobs", ("X-Api-Key", ExpectedKey.ToUpperInvariant()));

        Assert.False(result.NextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
    }

    [Fact]
    public async Task Request_with_valid_api_key_passes_through()
    {
        var result = await InvokeAsync(HttpMethods.Get, "/api/jobs", ("X-Api-Key", ExpectedKey));

        Assert.True(result.NextCalled);
        Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
    }

    [Fact]
    public async Task Empty_configured_api_key_rejects_every_request()
    {
        var result = await InvokeAsync(HttpMethods.Get, "/api/jobs", ("X-Api-Key", string.Empty), apiKey: " ");

        Assert.False(result.NextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
    }

    [Fact]
    public async Task Health_path_comparison_is_case_insensitive()
    {
        var result = await InvokeAsync(HttpMethods.Get, "/API/Health");

        Assert.True(result.NextCalled);
    }

    private static async Task<(int StatusCode, bool NextCalled)> InvokeAsync(
        string method,
        string path,
        (string Name, string Value)? header = null,
        string apiKey = ExpectedKey)
    {
        var nextCalled = false;
        var middleware = new ApiKeyMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            Options.Create(new ServerOptions { ApiKey = apiKey }));

        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        if (header is { } value)
        {
            context.Request.Headers[value.Name] = value.Value;
        }

        await middleware.InvokeAsync(context);
        return (context.Response.StatusCode, nextCalled);
    }
}
