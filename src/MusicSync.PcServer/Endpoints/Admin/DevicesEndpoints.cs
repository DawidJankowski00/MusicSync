using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Resources;
using static MusicSync.PcServer.Endpoints.Admin.LoginEndpoints;

namespace MusicSync.PcServer.Endpoints.Admin;

/// <summary>
/// Paired phones in the web configuration (owner login required): the list with paired and last-seen times,
/// add (QR code and key shown once), rename and remove with a confirmation page. Plain HTML forms, no scripts.
/// </summary>
public static class DevicesEndpoints
{
    public const string Path = AdminAuth.PathPrefix + "/devices";

    public static IEndpointRouteBuilder MapAdminDevicesEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path, ListAsync);
        app.MapPost($"{Path}/add", AddAsync);
        app.MapPost($"{Path}/{{id}}/rename", RenameAsync);
        app.MapGet($"{Path}/{{id}}/remove", ConfirmRemoveAsync);
        app.MapPost($"{Path}/{{id}}/remove", RemoveAsync);
        return app;
    }

    private static async Task<IResult> ListAsync(HttpContext context, DeviceRegistry devices, IOptions<ServerOptions> options, IAntiforgery antiforgery)
    {
        if (await AdminAuth.AuthenticateOwnerAsync(context) is null)
        {
            return Results.Redirect(AdminAuth.PathPrefix);
        }

        return ListPage(context, antiforgery, devices, options, message: null, error: null, StatusCodes.Status200OK);
    }

    private static async Task<IResult> AddAsync(HttpContext context, DeviceRegistry devices, IOptions<ServerOptions> options, IAntiforgery antiforgery)
    {
        if (await SignedInFormAsync(context, antiforgery) is not { } form)
        {
            return Results.StatusCode(StatusCodes.Status400BadRequest);
        }

        var name = form["name"].ToString().Trim();
        var serverUrl = DevicesPairing.NormalizeServerUrl(form["url"]);
        var error = name.Length == 0 ? AdminTexts.NameRequired : serverUrl is null ? AdminTexts.InvalidAddress : null;
        if (error is not null)
        {
            return ListPage(context, antiforgery, devices, options, null, error, StatusCodes.Status400BadRequest, name, form["url"]);
        }

        var added = devices.Add(name);
        var pairingUri = DevicesPairing.BuildUri(serverUrl!, added.ApiKey);
        var body = $"""
            <h1>{E(Format(AdminTexts.PairTitle, added.Device.Name))}</h1>
            <p>{E(AdminTexts.PairInstructions)}</p>
            <div class="qr" role="img" aria-label="QR">{DevicesPairing.QrSvg(pairingUri)}</div>
            <p>{E(Format(AdminTexts.KeyLabel, serverUrl!))}</p>
            <p><code>{E(added.ApiKey)}</code></p>
            <p class="error">{E(AdminTexts.ShownOnce)}</p>
            <p><a href="{Path}">{E(AdminTexts.DoneButton)}</a></p>
            """;
        return Page(context, antiforgery, body, StatusCodes.Status200OK);
    }

    private static async Task<IResult> RenameAsync(string id, HttpContext context, DeviceRegistry devices, IOptions<ServerOptions> options, IAntiforgery antiforgery)
    {
        if (await SignedInFormAsync(context, antiforgery) is not { } form)
        {
            return Results.StatusCode(StatusCodes.Status400BadRequest);
        }

        var name = form["name"].ToString().Trim();
        if (name.Length == 0)
        {
            return ListPage(context, antiforgery, devices, options, null, AdminTexts.NameRequired, StatusCodes.Status400BadRequest);
        }

        return devices.Rename(id, name)
            ? ListPage(context, antiforgery, devices, options, AdminTexts.Renamed, null, StatusCodes.Status200OK)
            : ListPage(context, antiforgery, devices, options, null, AdminTexts.NotFound, StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> ConfirmRemoveAsync(string id, HttpContext context, DeviceRegistry devices, IOptions<ServerOptions> options, IAntiforgery antiforgery)
    {
        if (await AdminAuth.AuthenticateOwnerAsync(context) is null)
        {
            return Results.Redirect(AdminAuth.PathPrefix);
        }

        var device = devices.List().FirstOrDefault(d => d.Id == id && !d.IsPrimary);
        if (device is null)
        {
            return ListPage(context, antiforgery, devices, options, null, AdminTexts.NotFound, StatusCodes.Status404NotFound);
        }

        var body = $"""
            <h1>{E(Format(AdminTexts.RemoveTitle, device.Name))}</h1>
            <p>{E(AdminTexts.RemoveText)}</p>
            <form method="post" action="{Path}/{Uri.EscapeDataString(device.Id)}/remove">
              %%CSRF%%
              <button>{E(AdminTexts.RemoveConfirmButton)}</button>
            </form>
            <p><a href="{Path}">{E(AdminTexts.Cancel)}</a></p>
            """;
        return Page(context, antiforgery, body, StatusCodes.Status200OK);
    }

    private static async Task<IResult> RemoveAsync(string id, HttpContext context, DeviceRegistry devices, IOptions<ServerOptions> options, IAntiforgery antiforgery)
    {
        if (await SignedInFormAsync(context, antiforgery) is null)
        {
            return Results.StatusCode(StatusCodes.Status400BadRequest);
        }

        var device = devices.List().FirstOrDefault(d => d.Id == id && !d.IsPrimary);
        return device is not null && devices.Revoke(device.Id)
            ? ListPage(context, antiforgery, devices, options, Format(AdminTexts.Removed, device.Name), null, StatusCodes.Status200OK)
            : ListPage(context, antiforgery, devices, options, null, AdminTexts.NotFound, StatusCodes.Status404NotFound);
    }

    /// <summary>The posted form when the owner is signed in and the anti-forgery token is valid, else null.</summary>
    private static async Task<IFormCollection?> SignedInFormAsync(HttpContext context, IAntiforgery antiforgery) =>
        await AdminAuth.AuthenticateOwnerAsync(context) is null ? null : await FormAsync(context, antiforgery);

    private static IResult ListPage(
        HttpContext context,
        IAntiforgery antiforgery,
        DeviceRegistry devices,
        IOptions<ServerOptions> options,
        string? message,
        string? error,
        int status,
        string? newName = null,
        string? serverUrl = null)
    {
        var items = string.Concat(devices.List().Select(device =>
        {
            var id = Uri.EscapeDataString(device.Id);
            var seen = device.LastSeenUtc is { } lastSeen ? Format(AdminTexts.LastSeen, When(lastSeen)) : AdminTexts.NeverSeen;
            var remove = device.IsPrimary
                ? $"""<p class="muted">{E(AdminTexts.PrimaryNote)}</p>"""
                : $"""<p><a href="{Path}/{id}/remove">{E(AdminTexts.RemoveButton)}</a></p>""";
            return $"""
                <div class="device">
                  <form method="post" action="{Path}/{id}/rename" class="inline">
                    %%CSRF%%
                    <label>{E(AdminTexts.NameLabel)}<input name="name" value="{E(device.Name)}" maxlength="{DeviceRegistry.MaxNameLength}" required></label>
                    <button>{E(AdminTexts.RenameButton)}</button>
                  </form>
                  <p class="muted">{E(Format(AdminTexts.PairedOn, When(device.CreatedAtUtc)))} · {E(seen)}</p>
                  {remove}
                </div>
                """;
        }));

        var url = serverUrl ?? DevicesPairing.SuggestServerUrl(context.Request, options.Value.Port);
        var body = $"""
            <p><a href="{AdminAuth.PathPrefix}">{E(AdminTexts.BackLink)}</a></p>
            <h1>{E(AdminTexts.DevicesTitle)}</h1>
            <p>{E(AdminTexts.DevicesIntro)}</p>
            {(message is null ? string.Empty : $"""<p class="ok" role="status">{E(message)}</p>""")}
            {Message(error)}
            {items}
            <h2>{E(AdminTexts.AddTitle)}</h2>
            <form method="post" action="{Path}/add">
              %%CSRF%%
              <label>{E(AdminTexts.NewNameLabel)}<input name="name" value="{E(newName ?? string.Empty)}" maxlength="{DeviceRegistry.MaxNameLength}" required></label>
              <label>{E(AdminTexts.ServerAddressLabel)}<input name="url" value="{E(url)}" inputmode="url" placeholder="http://192.168.1.20:5222" required></label>
              <p class="muted">{E(AdminTexts.ServerAddressHint)}</p>
              <button>{E(AdminTexts.AddButton)}</button>
            </form>
            """;
        return Page(context, antiforgery, body, status);
    }

    private static string When(DateTimeOffset time) => time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    private static string Format(string format, object value) => string.Format(CultureInfo.CurrentCulture, format, value);
}
