using Microsoft.Extensions.Options;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Configuration;
using MusicSync.PcServer.Endpoints;
using MusicSync.PcServer.Endpoints.Admin;
using MusicSync.PcServer.Endpoints.Health;
using MusicSync.PcServer.Localization;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

var app = Program.BuildApp(args);
app.Run();

public partial class Program
{
    /// <summary>
    /// Builds and configures the application host the same way as a normal start,
    /// so tests of startup and option validation do not need to run <c>WebApplicationFactory</c>.
    /// </summary>
    public static WebApplication BuildApp(
        string[] args,
        WebApplicationOptions? options = null,
        Action<WebApplicationBuilder>? configure = null,
        string? userConfigDirectory = null,
        string? exeDirectory = null,
        string? localAppDataDirectory = null,
        Func<string, bool>? isDirectoryWritable = null,
        Func<string, string?>? environment = null)
    {
        // MUSICSYNC_DATA_DIR / _PORT / _URLS (home server, container); tests pass their own environment.
        environment ??= Environment.GetEnvironmentVariable;
        var dataDirectory = ServerPaths.GetDataDirectory(environment);
        var builder = options is null
            ? WebApplication.CreateBuilder(args)
            : WebApplication.CreateBuilder(options);

        var effectiveUserConfigDir = ServerPaths.GetConfigDirectory(userConfigDirectory, environment);
        var effectiveExeDir = !string.IsNullOrWhiteSpace(exeDirectory)
            ? exeDirectory
            : !string.IsNullOrWhiteSpace(options?.ContentRootPath)
                ? options.ContentRootPath
                : AppContext.BaseDirectory;
        var extraExeSettingsDir = PathsEqual(effectiveExeDir, builder.Environment.ContentRootPath)
            ? null
            : effectiveExeDir;

        // Order: appsettings.json -> %APPDATA%\MusicSync\appsettings.Local.json -> file next to the exe / working folder.
        builder.Configuration.AddLocalMusicSyncSettings(null, effectiveUserConfigDir, extraExeSettingsDir);
        builder.Configuration.AddInMemoryCollection(ServerPaths.GetEnvironmentOverrides(environment));
        configure?.Invoke(builder);

        var serverOptions = builder.Configuration.GetSection(ServerOptions.SectionName).Get<ServerOptions>() ?? new ServerOptions();
        if (ServerPaths.GetUrlsOverride(environment) is { } urls)
        {
            builder.WebHost.UseUrls(urls);
        }
        else if (serverOptions.Port is > 0)
        {
            // The phone connects over the LAN, so the server listens on all interfaces.
            builder.WebHost.UseUrls($"http://0.0.0.0:{serverOptions.Port.Value}");
        }

        builder.Services.AddMusicSyncServerOptions(builder.Configuration);
        // Paired phones, each with its own key (devices.json next to appsettings.Local.json; MS-89).
        builder.Services.AddSingleton(sp => new DeviceRegistry(
            sp.GetRequiredService<IOptions<ServerOptions>>().Value.ApiKey,
            new JsonDeviceStore(builder.Configuration[$"{ServerOptions.SectionName}:DevicesFile"] is { Length: > 0 } devicesFile
                ? devicesFile
                : Path.Combine(effectiveUserConfigDir, JsonDeviceStore.FileName))));
        // Owner login of the web configuration under /admin (separate from the phone API keys).
        builder.Services.AddMusicSyncAdmin(builder.Configuration, effectiveUserConfigDir);
        // The same settings file the Windows tray app edits, for the web settings page (MS-92).
        builder.Services.AddAdminSettings(builder.Configuration, effectiveUserConfigDir);
        builder.Services.PostConfigure<ServerOptions>(opts =>
        {
            if (string.IsNullOrWhiteSpace(builder.Configuration[$"{ServerOptions.SectionName}:{nameof(ServerOptions.WorkDirectory)}"]))
            {
                opts.WorkDirectory = ServerPaths.ResolveDefaultWorkDirectory(effectiveExeDir, localAppDataDirectory, isDirectoryWritable, dataDirectory);
            }
        });

        builder.Services
            .AddOptions<ToolBootstrapperOptions>()
            .Bind(builder.Configuration.GetSection(ToolBootstrapperOptions.SectionName))
            .PostConfigure<IConfiguration>((opts, config) =>
            {
                if (string.IsNullOrWhiteSpace(config[$"{ToolBootstrapperOptions.SectionName}:{nameof(ToolBootstrapperOptions.ToolsDirectory)}"]))
                {
                    opts.ToolsDirectory = ServerPaths.ResolveDefaultToolsDirectory(
                        effectiveExeDir,
                        localAppDataDirectory,
                        isDirectoryWritable,
                        dataDirectory);
                }
            });

        builder.Services.AddToolAutoUpdateOptions(builder.Configuration);

        builder.Services.AddSpotifyDirect(builder.Configuration);

        builder.Services.AddHttpClient();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IToolProcessRunner, SystemToolProcessRunner>();
        builder.Services.AddSingleton<IStreamingProcessRunner, ProcessRunner>();
        builder.Services.AddSingleton(sp => new ToolBootstrapper(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(),
            sp.GetRequiredService<IOptions<ToolBootstrapperOptions>>().Value,
            sp.GetRequiredService<IToolProcessRunner>(),
            sp.GetRequiredService<ILogger<ToolBootstrapper>>()));
        builder.Services.AddSingleton<IToolUpdateRunner>(sp => sp.GetRequiredService<ToolBootstrapper>());
        // Fresh install: missing yt-dlp, FFmpeg and spotDL are downloaded in the background after startup (Tools:DownloadMissingOnStartup).
        builder.Services.AddSingleton(sp => new ToolBootstrapperStartupService(
            sp.GetRequiredService<ToolBootstrapper>(),
            sp.GetRequiredService<IOptions<ToolBootstrapperOptions>>().Value,
            sp.GetRequiredService<ILogger<ToolBootstrapperStartupService>>()));
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ToolBootstrapperStartupService>());
        // Shared by the download queue and the tools update, so that they never run at the same time.
        builder.Services.AddSingleton<ToolUseGate>();
        builder.Services.AddSingleton(sp =>
            ToolUpdatePolicy.Create(OperatingSystem.IsWindows(), sp.GetRequiredService<IOptions<ToolAutoUpdateOptions>>().Value));
        builder.Services.AddSingleton<ToolUpdateService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ToolUpdateService>());
        builder.Services.AddSingleton<ToolAutoUpdateScheduler>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ToolAutoUpdateScheduler>());
        builder.Services.AddSingleton<IEngineAvailabilityProbe, ToolEngineAvailabilityProbe>();
        builder.Services.AddMusicSyncJobQueue();
        // Safety net: jobs the phone did not delete disappear from disk after JobCleanup:MaxAgeHours (24 h by default).
        builder.Services.AddJobCleanup(builder.Configuration);

        // Engine 1 (spotDL) is the server's default engine: it handles jobs with "engine": "spotDl".
        // The SpotDl section in appsettings(.Local).json can override the program and FFmpeg; without it
        // spotdl/FFmpeg come from the tools/ folder (if they are there), otherwise from PATH. The paths are
        // resolved for every job, because the tools may be downloaded in the background after startup.
        builder.Services.AddSingleton(sp =>
        {
            var section = sp.GetRequiredService<IConfiguration>().GetSection(SpotDlProviderOptions.SectionName);
            return section.Get<SpotDlProviderOptions>() ?? new SpotDlProviderOptions();
        });
        builder.Services.AddSingleton(sp =>
        {
            var configuration = sp.GetRequiredService<IConfiguration>();
            var explicitExecutablePath = !string.IsNullOrWhiteSpace(
                configuration[
                    $"{SpotDlProviderOptions.SectionName}:{nameof(SpotDlProviderOptions.ExecutablePath)}"]);

            return new SpotDlToolPathResolver(
                sp.GetRequiredService<SpotDlProviderOptions>(),
                sp.GetRequiredService<IOptions<ToolBootstrapperOptions>>().Value.ToolsDirectory,
                explicitExecutablePath);
        });
        builder.Services.AddKeyedSingleton<IDownloadProvider>(DownloadEngine.SpotDl, (sp, _) =>
            new SpotDlProvider(
                sp.GetRequiredService<SpotDlProviderOptions>(),
                sp.GetRequiredService<IStreamingProcessRunner>(),
                sp.GetRequiredService<ILogger<SpotDlProvider>>(),
                sp.GetRequiredService<SpotDlToolPathResolver>()));

        // Reading the current playlist contents (spotdl save) for live playlist updates on the phone.
        builder.Services.AddSingleton(sp =>
            sp.GetRequiredService<IConfiguration>().GetSection(PlaylistSnapshotOptions.SectionName).Get<PlaylistSnapshotOptions>()
            ?? new PlaylistSnapshotOptions());
        builder.Services.AddSingleton<IPlaylistReader>(sp => new PlaylistReader(
            sp.GetRequiredService<SpotDlProviderOptions>(),
            sp.GetRequiredService<PlaylistSnapshotOptions>(),
            sp.GetRequiredService<IStreamingProcessRunner>(),
            sp.GetRequiredService<ILogger<PlaylistReader>>(),
            sp.GetRequiredService<SpotDlToolPathResolver>()));
        builder.Services.AddSingleton(sp => new PlaylistSnapshotService(
            sp.GetRequiredService<IPlaylistReader>(),
            sp.GetRequiredService<PlaylistSnapshotOptions>(),
            TimeProvider.System,
            sp.GetRequiredService<ILogger<PlaylistSnapshotService>>(),
            sp.GetRequiredService<ToolUseGate>()));
        builder.Services.AddSingleton(sp =>
        {
            // JobLimits:NoProgressMinutes and JobLimits:MaxHours stop a hung download.
            var options = sp.GetRequiredService<IConfiguration>().GetSection(JobQueueOptions.LimitsSectionName).Get<JobQueueOptions>()
                          ?? new JobQueueOptions();
            options.DownloadsDirectory = sp.GetRequiredService<IOptions<ServerOptions>>().Value.WorkDirectory;
            return options;
        });

        // Ten sam kontrakt JSON co w aplikacji mobilnej: camelCase, enumy jako tekst, ostre pola wymagane.
        builder.Services.ConfigureHttpJsonOptions(httpOptions =>
        {
            var contract = MusicSyncJson.CreateOptions();
            httpOptions.SerializerOptions.PropertyNamingPolicy = contract.PropertyNamingPolicy;
            httpOptions.SerializerOptions.PropertyNameCaseInsensitive = contract.PropertyNameCaseInsensitive;
            httpOptions.SerializerOptions.RespectNullableAnnotations = contract.RespectNullableAnnotations;
            httpOptions.SerializerOptions.RespectRequiredConstructorParameters = contract.RespectRequiredConstructorParameters;
            foreach (var converter in contract.Converters)
            {
                httpOptions.SerializerOptions.Converters.Add(converter);
            }
        });

        // Odpowiadanie telefonowi na wyszukiwanie serwera w sieci lokalnej (UDP, Server:Discovery:Enabled/Port).
        builder.Services.AddDiscoveryResponder();

        var app = builder.Build();

        // Texts for the phone follow its Accept-Language header (English by default, Polish for pl).
        app.UseRequestLocalization(ServerCulture.CreateRequestLocalizationOptions());
        // Phone API keys guard everything except /admin, which has its own owner login.
        app.UseWhen(context => !AdminAuth.IsAdminPath(context.Request.Path), api => api.UseMiddleware<ApiKeyMiddleware>());
        app.MapHealthEndpoints();
        app.MapJobsEndpoints();
        app.MapToolsEndpoints();
        app.MapPlaylistsEndpoints();
        app.MapAdminStatusAndSettingsEndpoints();
        app.MapAdminLoginEndpoints();
        app.MapAdminDevicesEndpoints();

        return app;
    }

    // The same tools/ locations in which ToolBootstrapper detects the tools are used by
    // SpotDlToolPathResolver at the start of every job — they are not frozen in singleton options.

    private static bool PathsEqual(string left, string right) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            StringComparison.OrdinalIgnoreCase);
}
