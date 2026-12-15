using System.Globalization;
using System.Resources;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Configuration;
using MusicSync.PcServer.Services;
using static MusicSync.PcServer.Endpoints.Admin.LoginEndpoints;

namespace MusicSync.PcServer.Endpoints.Admin;

/// <summary>Texts of the status and settings pages (<c>Resources/AdminSettings.resx</c>, Polish in <c>.pl.resx</c>).</summary>
public static class AdminSettingsTexts
{
    private static readonly ResourceManager Resources =
        new("MusicSync.PcServer.Resources.AdminSettings", typeof(AdminSettingsTexts).Assembly);

    public static string Get(string name) =>
        Resources.GetString(name, CultureInfo.CurrentUICulture)
        ?? throw new InvalidOperationException($"Missing admin text '{name}'.");

    public static string Format(string name, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(name), args);
}

/// <summary>The settings file shared with the Windows tray app, and what the running server started with.</summary>
public sealed class AdminSettingsContext(ServerSettingsStore store, IConfiguration configuration, string? localOverrideFile)
{
    public ServerSettingsStore Store { get; } = store;

    /// <summary>A higher-priority <c>appsettings.Local.json</c> (next to the program) that hides the edited file.</summary>
    public string? LocalOverrideFile { get; } = localOverrideFile;

    /// <summary>The port the server was started with, from the configuration it read at start.</summary>
    public int RunningPort => configuration.GetValue<int?>($"{ServerOptions.SectionName}:Port") ?? ServerPaths.DefaultPort;

    public bool RunningDiscovery => configuration.GetValue($"{ServerOptions.SectionName}:Discovery:Enabled", true);

    /// <summary>The variable that sets the listen port or addresses, or null when the settings file does.</summary>
    public static string? PortEnvironmentVariable(Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        return !string.IsNullOrWhiteSpace(environment(ServerPaths.UrlsEnvVar)) ? ServerPaths.UrlsEnvVar
            : !string.IsNullOrWhiteSpace(environment(ServerPaths.PortEnvVar)) ? ServerPaths.PortEnvVar
            : null;
    }
}

/// <summary>
/// <c>/admin/settings</c>: the settings of the Windows configuration window (port, LAN discovery, tools auto-update,
/// app update check) saved through <see cref="ServerSettingsStore"/>, which rewrites only its own fields, so the tray
/// app and this page never overwrite each other's other settings. The server reads its settings at start, so every
/// change says that a restart applies it.
/// </summary>
public static class SettingsEndpoints
{
    public const string Path = AdminAuth.PathPrefix + "/settings";

    public static IServiceCollection AddAdminSettings(this IServiceCollection services, IConfiguration configuration, string configDirectory)
    {
        services.AddSingleton(sp =>
        {
            // Read when first used: test hosts add their configuration after the services are registered.
            var settingsFile = configuration[$"{ServerOptions.SectionName}:SettingsFile"] is { Length: > 0 } file
                ? file
                : ServerPaths.GetUserSettingsFilePath(configDirectory);
            return new AdminSettingsContext(
                new ServerSettingsStore(settingsFile),
                configuration,
                OverridingFile(
                    settingsFile,
                    ServerPaths.FindLocalOverrideSettingsFile(
                        sp.GetRequiredService<IWebHostEnvironment>().ContentRootPath,
                        AppContext.BaseDirectory)));
        });
        return services;
    }

    /// <summary>The file next to the program, unless it is the edited file itself (config folder = program folder).</summary>
    public static string? OverridingFile(string settingsFile, string? candidate) =>
        candidate is not null
        && !string.Equals(
            System.IO.Path.GetFullPath(candidate),
            System.IO.Path.GetFullPath(settingsFile),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            ? candidate
            : null;

    public static IEndpointRouteBuilder MapAdminStatusAndSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path, ShowAsync);
        app.MapPost(Path, SaveAsync);
        app.MapGet(StatusEndpoints.Path, StatusEndpoints.ShowAsync);
        return app;
    }

    private static async Task<IResult> ShowAsync(HttpContext context, AdminSettingsContext settings, IOptions<ToolAutoUpdateOptions> autoUpdate, IAntiforgery antiforgery)
    {
        if (await AdminAuth.AuthenticateOwnerAsync(context) is null)
        {
            return Results.Redirect(AdminAuth.PathPrefix);
        }

        return SettingsPage(context, antiforgery, settings, autoUpdate.Value, message: null, error: null, StatusCodes.Status200OK);
    }

    private static async Task<IResult> SaveAsync(HttpContext context, AdminSettingsContext settings, IOptions<ToolAutoUpdateOptions> autoUpdate, IAntiforgery antiforgery)
    {
        if (await AdminAuth.AuthenticateOwnerAsync(context) is null || await FormAsync(context, antiforgery) is not { } form)
        {
            return Results.StatusCode(StatusCodes.Status400BadRequest);
        }

        var portFromEnvironment = AdminSettingsContext.PortEnvironmentVariable() is not null;
        try
        {
            var current = settings.Store.Load();
            var port = current.Port;
            if (!portFromEnvironment)
            {
                var portText = form["port"].ToString().Trim();
                if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535)
                {
                    return SettingsPage(context, antiforgery, settings, autoUpdate.Value, null, AdminSettingsTexts.Get("InvalidPort"), StatusCodes.Status400BadRequest, portText);
                }
            }

            var discovery = IsChecked(form, "discovery");
            var changed = port != current.Port || discovery != current.Discovery.Enabled;
            if (changed)
            {
                // Only the fields of this form: the key and the discovery port stay as they are (or absent).
                settings.Store.SavePortAndDiscovery(portFromEnvironment ? null : port, discovery);
            }

            if (OperatingSystem.IsWindows())
            {
                var toolsAutoUpdate = IsChecked(form, "toolsAutoUpdate");
                if (toolsAutoUpdate != (settings.Store.LoadToolsAutoUpdate() ?? autoUpdate.Value.Enabled))
                {
                    settings.Store.SaveToolsAutoUpdate(toolsAutoUpdate);
                    changed = true;
                }

                var appAutoCheck = IsChecked(form, "appAutoCheck");
                if (appAutoCheck != settings.Store.LoadUpdateSettings().AutoCheck)
                {
                    settings.Store.SaveUpdateSettings(new ServerUpdateSettings(appAutoCheck));
                    changed = true;
                }
            }

            return SettingsPage(
                context, antiforgery, settings, autoUpdate.Value,
                AdminSettingsTexts.Get(changed ? "Saved" : "SavedNoChange"), null, StatusCodes.Status200OK);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return SettingsPage(
                context, antiforgery, settings, autoUpdate.Value, null,
                AdminSettingsTexts.Format("SaveFailed", ex.Message), StatusCodes.Status500InternalServerError);
        }
    }

    private static bool IsChecked(IFormCollection form, string name) =>
        string.Equals(form[name].ToString(), "on", StringComparison.OrdinalIgnoreCase);

    private static IResult SettingsPage(
        HttpContext context,
        IAntiforgery antiforgery,
        AdminSettingsContext settings,
        ToolAutoUpdateOptions autoUpdate,
        string? message,
        string? error,
        int status,
        string? portText = null)
    {
        ServerSettings current;
        bool toolsAutoUpdate;
        bool appAutoCheck;
        try
        {
            current = settings.Store.Load();
            toolsAutoUpdate = settings.Store.LoadToolsAutoUpdate() ?? autoUpdate.Enabled;
            appAutoCheck = settings.Store.LoadUpdateSettings().AutoCheck;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return Page(context, antiforgery, $"<h1>{E(AdminSettingsTexts.Get("SettingsTitle"))}</h1>{Message(AdminSettingsTexts.Format("SaveFailed", ex.Message))}", StatusCodes.Status500InternalServerError);
        }

        var envVariable = AdminSettingsContext.PortEnvironmentVariable();
        var portField = envVariable is null
            ? $"""
              <label>{E(AdminSettingsTexts.Get("PortLabel"))}<input name="port" inputmode="numeric" value="{E(portText ?? current.Port.ToString(CultureInfo.InvariantCulture))}" required></label>
              <p>{E(AdminSettingsTexts.Get("PortHint"))}</p>
              """
            : $"""<p>{E(AdminSettingsTexts.Format("PortFromEnvironment", envVariable))}</p>""";
        var windowsOnly = OperatingSystem.IsWindows()
            ? $"""
              {Checkbox("toolsAutoUpdate", AdminSettingsTexts.Get("ToolsAutoUpdateLabel"), toolsAutoUpdate)}
              {Checkbox("appAutoCheck", AdminSettingsTexts.Get("AppAutoCheckLabel"), appAutoCheck)}
              """
            : string.Empty;
        var body = $"""
            <p><a href="{AdminAuth.PathPrefix}">{E(AdminSettingsTexts.Get("BackLink"))}</a></p>
            <h1>{E(AdminSettingsTexts.Get("SettingsTitle"))}</h1>
            <p>{E(AdminSettingsTexts.Format("SettingsIntro", settings.Store.FilePath))}</p>
            {(settings.LocalOverrideFile is { } overrideFile ? Message(AdminSettingsTexts.Format("OverrideWarning", overrideFile)) : string.Empty)}
            {(message is null ? string.Empty : $"""<p role="status"><strong>{E(message)}</strong></p>""")}
            {Message(error)}
            <form method="post" action="{Path}">
              %%CSRF%%
              {portField}
              {Checkbox("discovery", AdminSettingsTexts.Get("DiscoveryLabel"), current.Discovery.Enabled)}
              {windowsOnly}
              <button>{E(AdminSettingsTexts.Get("SaveButton"))}</button>
            </form>
            <p>{E(AdminSettingsTexts.Get("NotApplicable"))}</p>
            """;
        return Page(context, antiforgery, body, status);
    }

    private static string Checkbox(string name, string label, bool isChecked) =>
        $"""<label style="display:flex;gap:.5rem;align-items:center"><input type="checkbox" name="{name}" style="width:auto;margin:0"{(isChecked ? " checked" : string.Empty)}>{E(label)}</label>""";
}
