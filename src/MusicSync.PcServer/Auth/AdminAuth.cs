using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using MusicSync.PcServer.Configuration;

namespace MusicSync.PcServer.Auth;

/// <summary>
/// Login to the web configuration under <c>/admin</c>: an owner password (set once with a setup code printed in the
/// server log), a cookie limited to <c>/admin</c>, and nothing shared with the phone API: phone keys never open
/// <c>/admin</c> and the admin cookie never opens <c>/api</c>.
/// </summary>
public static class AdminAuth
{
    public const string Scheme = "MusicSyncAdmin";
    public const string PathPrefix = "/admin";
    public const string CookieName = "MusicSync.Admin";
    public const string AntiforgeryCookieName = "MusicSync.Admin.Csrf";
    public const string AntiforgeryFieldName = "__csrf";
    public const string StampClaim = "musicsync:admin-stamp";
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(8);

    /// <summary>Set to <c>1</c> or <c>true</c> to clear the owner password at start (remove it afterwards).</summary>
    public const string ResetEnvVar = "MUSICSYNC_ADMIN_RESET";

    /// <summary>A file with this name in the config folder clears the owner password at start and is then deleted.</summary>
    public const string ResetFileName = "reset-admin-password";

    public static bool IsAdminPath(PathString path) =>
        path.StartsWithSegments(PathPrefix, StringComparison.OrdinalIgnoreCase);

    public static IServiceCollection AddMusicSyncAdmin(this IServiceCollection services, IConfiguration configuration, string configDirectory)
    {
        services.AddSingleton(_ => new AdminPasswordStore(
            configuration[$"{ServerOptions.SectionName}:AdminFile"] is { Length: > 0 } file
                ? file
                : Path.Combine(configDirectory, AdminPasswordStore.FileName),
            configuration.GetValue($"{ServerOptions.SectionName}:AdminPasswordIterations", AdminPasswordStore.DefaultIterations)));
        services.AddSingleton<AdminLoginThrottle>(sp => new AdminLoginThrottle(sp.GetService<TimeProvider>()));
        services.AddSingleton<AdminSetupCode>();
        services.AddHostedService(sp => new AdminStartup(
            sp.GetRequiredService<AdminPasswordStore>(),
            sp.GetRequiredService<AdminSetupCode>(),
            configuration[$"{ServerOptions.SectionName}:AdminResetFile"] is { Length: > 0 } resetFile
                ? resetFile
                : Path.Combine(configDirectory, ResetFileName),
            sp.GetRequiredService<ILogger<AdminStartup>>()));

        // No default scheme: only the /admin endpoints authenticate with this cookie, /api never looks at it.
        services.AddAuthentication()
            .AddCookie(Scheme, options =>
            {
                options.Cookie.Name = CookieName;
                options.Cookie.Path = PathPrefix;
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; // a home server is often plain http on the LAN
                options.ExpireTimeSpan = SessionLifetime;
                options.SlidingExpiration = true;
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnValidatePrincipal = context =>
                {
                    // A new password or a reset gives a new stamp, which signs out every older session.
                    var store = context.HttpContext.RequestServices.GetRequiredService<AdminPasswordStore>();
                    var stamp = context.Principal?.FindFirstValue(StampClaim);
                    if (stamp is null || store.SessionStamp is not { } current || !string.Equals(stamp, current, StringComparison.Ordinal))
                    {
                        context.RejectPrincipal();
                    }

                    return Task.CompletedTask;
                };
            });

        services.AddAntiforgery(options =>
        {
            options.Cookie.Name = AntiforgeryCookieName;
            options.Cookie.Path = PathPrefix;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.FormFieldName = AntiforgeryFieldName;
            options.SuppressXFrameOptionsHeader = false;
        });

        return services;
    }

    /// <summary>The signed-in owner of this request, or null. Also sets <see cref="HttpContext.User"/> (used by anti-forgery).</summary>
    public static async Task<ClaimsPrincipal?> AuthenticateOwnerAsync(HttpContext context)
    {
        var result = await context.AuthenticateAsync(Scheme);
        if (result.Succeeded && result.Principal is { } principal)
        {
            context.User = principal;
            return principal;
        }

        context.User = new ClaimsPrincipal(new ClaimsIdentity());
        return null;
    }

    public static async Task SignInOwnerAsync(HttpContext context, string stamp)
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "owner"), new Claim(StampClaim, stamp)],
            Scheme);
        await context.SignInAsync(Scheme, new ClaimsPrincipal(identity));
    }

    public static Task SignOutOwnerAsync(HttpContext context) => context.SignOutAsync(Scheme);
}

/// <summary>
/// The one-time setup code that lets the first visitor of <c>/admin</c> set the owner password. It exists only while
/// there is no password, lives only in memory and is printed in the server log, so only someone who can read the
/// log (the owner) can use it.
/// </summary>
public sealed class AdminSetupCode(AdminPasswordStore store, ILogger<AdminSetupCode> logger)
{
    public const int Length = 10;

    private readonly Lock _gate = new();
    private string? _code;

    /// <summary>The current code (created and logged when needed), or null when a password is set.</summary>
    public string? Current
    {
        get
        {
            lock (_gate)
            {
                if (store.HasPassword)
                {
                    _code = null;
                    return null;
                }

                if (_code is null)
                {
                    _code = ApiKeyGenerator.Generate(Length);
                    logger.LogWarning(
                        "The web configuration has no owner password yet. One-time setup code: {SetupCode}. " +
                        "Open http://<this server>:<port>{AdminPath} and enter it to set the password.",
                        _code,
                        AdminAuth.PathPrefix);
                }

                return _code;
            }
        }
    }

    /// <summary>True when <paramref name="code"/> is the current code (constant time, case and spaces ignored).</summary>
    public bool Matches(string? code)
    {
        var expected = Current;
        if (expected is null || string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var normalized = code.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal).Trim().ToUpperInvariant();
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(normalized)),
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
    }

    /// <summary>Forgets the code once the password is set (it cannot be used twice).</summary>
    public void Consume()
    {
        lock (_gate)
        {
            _code = null;
        }
    }
}

/// <summary>At start: applies a requested password reset, then prints the setup code when there is no password.</summary>
internal sealed class AdminStartup(
    AdminPasswordStore store,
    AdminSetupCode setupCode,
    string resetFilePath,
    ILogger<AdminStartup> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var fromEnv = Environment.GetEnvironmentVariable(AdminAuth.ResetEnvVar) is { } value
            && (value.Trim() == "1" || value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase));
        var fromFile = File.Exists(resetFilePath);
        if (fromEnv || fromFile)
        {
            store.Clear();
            if (fromFile)
            {
                File.Delete(resetFilePath);
            }

            logger.LogWarning(
                "The web configuration password was cleared ({Source}).",
                fromFile ? $"file {AdminAuth.ResetFileName}" : $"{AdminAuth.ResetEnvVar}; remove the variable now");
        }

        _ = setupCode.Current; // logs the code when there is no password
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
