using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Resources;
using AdminTexts = MusicSync.PcServer.Resources.AdminTexts;

namespace MusicSync.PcServer.Endpoints.Admin;

/// <summary>
/// <c>GET /admin</c> (setup, login or the signed-in page), <c>POST /admin/setup</c>, <c>/admin/login</c> and
/// <c>/admin/logout</c>. Plain HTML forms with an anti-forgery token; texts follow the browser language.
/// </summary>
public static class LoginEndpoints
{
    public static IEndpointRouteBuilder MapAdminLoginEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(AdminAuth.PathPrefix, ShowAsync);
        app.MapPost($"{AdminAuth.PathPrefix}/setup", SetupAsync);
        app.MapPost($"{AdminAuth.PathPrefix}/login", LoginAsync);
        app.MapPost($"{AdminAuth.PathPrefix}/logout", LogoutAsync);
        return app;
    }

    private static async Task<IResult> ShowAsync(HttpContext context, AdminPasswordStore store, AdminSetupCode setupCode, IAntiforgery antiforgery)
    {
        var owner = await AdminAuth.AuthenticateOwnerAsync(context);
        return owner is not null
            ? Page(context, antiforgery, SignedInBody(), StatusCodes.Status200OK)
            : store.HasPassword
                ? Page(context, antiforgery, LoginBody(null), StatusCodes.Status200OK)
                : SetupPage(context, antiforgery, setupCode, null, StatusCodes.Status200OK);
    }

    private static async Task<IResult> SetupAsync(
        HttpContext context, AdminPasswordStore store, AdminSetupCode setupCode, AdminLoginThrottle throttle, IAntiforgery antiforgery)
    {
        await AdminAuth.AuthenticateOwnerAsync(context);
        if (await FormAsync(context, antiforgery) is not { } form)
        {
            return SetupPage(context, antiforgery, setupCode, ServerMessages.AdminFormExpired, StatusCodes.Status400BadRequest);
        }

        if (store.HasPassword)
        {
            return Page(context, antiforgery, LoginBody(ServerMessages.AdminAlreadySet), StatusCodes.Status409Conflict);
        }

        var client = ClientOf(context);
        if (Locked(throttle, client) is { } locked)
        {
            return SetupPage(context, antiforgery, setupCode, locked, StatusCodes.Status429TooManyRequests);
        }

        if (!setupCode.Matches(form["code"]))
        {
            throttle.RecordFailure(client);
            return SetupPage(context, antiforgery, setupCode, Locked(throttle, client) ?? ServerMessages.AdminWrongCode, StatusCodes.Status401Unauthorized);
        }

        string password = form["password"].ToString();
        var problem = AdminPasswordStore.ValidateNewPassword(password) switch
        {
            "too-short" => string.Format(CultureInfo.CurrentCulture, ServerMessages.AdminPasswordTooShort, AdminPasswordStore.MinPasswordLength),
            "too-long" => ServerMessages.AdminPasswordTooLong,
            _ => password != form["confirm"].ToString() ? ServerMessages.AdminPasswordsDiffer : null
        };
        if (problem is not null)
        {
            return SetupPage(context, antiforgery, setupCode, problem, StatusCodes.Status400BadRequest);
        }

        store.SetPassword(password);
        setupCode.Consume();
        throttle.RecordSuccess(client);
        await AdminAuth.SignInOwnerAsync(context, store.SessionStamp!);
        return Results.Redirect(AdminAuth.PathPrefix, permanent: false, preserveMethod: false);
    }

    private static async Task<IResult> LoginAsync(
        HttpContext context, AdminPasswordStore store, AdminSetupCode setupCode, AdminLoginThrottle throttle, IAntiforgery antiforgery)
    {
        await AdminAuth.AuthenticateOwnerAsync(context);
        if (await FormAsync(context, antiforgery) is not { } form)
        {
            return Page(context, antiforgery, LoginBody(ServerMessages.AdminFormExpired), StatusCodes.Status400BadRequest);
        }

        if (!store.HasPassword)
        {
            return SetupPage(context, antiforgery, setupCode, null, StatusCodes.Status409Conflict);
        }

        var client = ClientOf(context);
        if (Locked(throttle, client) is { } locked)
        {
            return Page(context, antiforgery, LoginBody(locked), StatusCodes.Status429TooManyRequests);
        }

        if (!store.Verify(form["password"].ToString()))
        {
            throttle.RecordFailure(client);
            return Page(context, antiforgery, LoginBody(Locked(throttle, client) ?? ServerMessages.AdminWrongPassword), StatusCodes.Status401Unauthorized);
        }

        throttle.RecordSuccess(client);
        await AdminAuth.SignInOwnerAsync(context, store.SessionStamp!);
        return Results.Redirect(AdminAuth.PathPrefix, permanent: false, preserveMethod: false);
    }

    private static async Task<IResult> LogoutAsync(HttpContext context, IAntiforgery antiforgery)
    {
        await AdminAuth.AuthenticateOwnerAsync(context);
        if (await FormAsync(context, antiforgery) is null)
        {
            return Results.StatusCode(StatusCodes.Status400BadRequest);
        }

        await AdminAuth.SignOutOwnerAsync(context);
        return Results.Redirect(AdminAuth.PathPrefix, permanent: false, preserveMethod: false);
    }

    /// <summary>The posted form when its anti-forgery token is valid, else null.</summary>
    internal static async Task<IFormCollection?> FormAsync(HttpContext context, IAntiforgery antiforgery)
    {
        if (!context.Request.HasFormContentType)
        {
            return null;
        }

        try
        {
            await antiforgery.ValidateRequestAsync(context);
            return await context.Request.ReadFormAsync();
        }
        catch (AntiforgeryValidationException)
        {
            return null;
        }
    }

    private static string? Locked(AdminLoginThrottle throttle, string client) =>
        throttle.LockedUntil(client) is { } until
            ? string.Format(
                CultureInfo.CurrentCulture,
                ServerMessages.AdminLockedOut,
                Math.Max(1, (int)Math.Ceiling((until - DateTimeOffset.UtcNow).TotalMinutes)))
            : null;

    private static string ClientOf(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static IResult SetupPage(HttpContext context, IAntiforgery antiforgery, AdminSetupCode setupCode, string? message, int status)
    {
        _ = setupCode.Current; // make sure a code exists and is in the log
        return Page(context, antiforgery, SetupBody(message), status);
    }

    private static string SetupBody(string? message) =>
        $"""
        <h1>{E(ServerMessages.AdminSetupTitle)}</h1>
        <p>{E(ServerMessages.AdminSetupIntro)}</p>
        {Message(message)}
        <form method="post" action="{AdminAuth.PathPrefix}/setup">
          %%CSRF%%
          <label>{E(ServerMessages.AdminSetupCodeLabel)}<input name="code" autocomplete="off" required></label>
          <label>{E(string.Format(CultureInfo.CurrentCulture, ServerMessages.AdminNewPasswordLabel, AdminPasswordStore.MinPasswordLength))}<input name="password" type="password" autocomplete="new-password" minlength="{AdminPasswordStore.MinPasswordLength}" required></label>
          <label>{E(ServerMessages.AdminConfirmPasswordLabel)}<input name="confirm" type="password" autocomplete="new-password" required></label>
          <button>{E(ServerMessages.AdminSetupButton)}</button>
        </form>
        """;

    private static string LoginBody(string? message) =>
        $"""
        <h1>{E(ServerMessages.AdminLoginTitle)}</h1>
        {Message(message)}
        <form method="post" action="{AdminAuth.PathPrefix}/login">
          %%CSRF%%
          <label>{E(ServerMessages.AdminPasswordLabel)}<input name="password" type="password" autocomplete="current-password" required autofocus></label>
          <button>{E(ServerMessages.AdminLoginButton)}</button>
        </form>
        """;

    private static string SignedInBody() =>
        $"""
        <h1>{E(ServerMessages.AdminTitle)}</h1>
        <p><a href="{StatusEndpoints.Path}">{E(AdminSettingsTexts.Get("StatusLink"))}</a> · <a href="{SettingsEndpoints.Path}">{E(AdminSettingsTexts.Get("SettingsLink"))}</a></p>
        <p>{E(ServerMessages.AdminSignedIn)}</p>
        <p><a href="{AdminAuth.PathPrefix}/devices">{E(AdminTexts.DevicesLink)}</a></p>
        <form method="post" action="{AdminAuth.PathPrefix}/logout">
          %%CSRF%%
          <button>{E(ServerMessages.AdminLogoutButton)}</button>
        </form>
        """;

    internal static string Message(string? message) =>
        message is null ? string.Empty : $"""<p class="error" role="alert">{E(message)}</p>""";

    internal static IResult Page(HttpContext context, IAntiforgery antiforgery, string body, int status)
    {
        var tokens = antiforgery.GetAndStoreTokens(context);
        var csrf = $"""<input type="hidden" name="{E(tokens.FormFieldName)}" value="{E(tokens.RequestToken ?? string.Empty)}">""";
        var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pl" ? "pl" : "en";
        var html = $$"""
            <!DOCTYPE html>
            <html lang="{{language}}">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{E(ServerMessages.AdminTitle)}}</title>
            <style>
            body{font-family:system-ui,sans-serif;max-width:28rem;margin:2rem auto;padding:0 1rem;line-height:1.5}
            label{display:block;margin:.75rem 0}input{display:block;width:100%;padding:.5rem;margin-top:.25rem;box-sizing:border-box}
            button{padding:.5rem 1rem;margin-top:.5rem}.error{color:#b00020}.ok{color:#1b5e20}
            .device{border:1px solid #ccc;border-radius:.5rem;padding:.75rem;margin:.75rem 0}.muted{color:#666;font-size:.9rem}
            .inline{display:flex;gap:.5rem;align-items:flex-end}.inline label{flex:1;margin:0}.inline button{margin:0}
            .qr svg{width:100%;max-width:18rem;height:auto;display:block;margin:1rem auto;background:#fff}
            code{word-break:break-all;font-size:1.1rem}
            </style>
            </head>
            <body>
            {{body.Replace("%%CSRF%%", csrf, StringComparison.Ordinal)}}
            </body>
            </html>
            """;

        var headers = context.Response.Headers;
        headers.CacheControl = "no-store";
        headers["X-Content-Type-Options"] = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
        return Results.Content(html, "text/html; charset=utf-8", Encoding.UTF8, status);
    }

    internal static string E(string value) => WebUtility.HtmlEncode(value);
}
