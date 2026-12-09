using Microsoft.Extensions.Options;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Configuration;
using MusicSync.PcServer.Endpoints;
using MusicSync.PcServer.Endpoints.Health;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

var app = Program.BuildApp(args);
app.Run();

public partial class Program
{
    /// <summary>
    /// Buduje i konfiguruje host aplikacji tą samą ścieżką co normalny start,
    /// dzięki czemu testy startu i walidacji opcji nie muszą uruchamiać <c>WebApplicationFactory</c>.
    /// </summary>
    public static WebApplication BuildApp(
        string[] args,
        WebApplicationOptions? options = null,
        Action<WebApplicationBuilder>? configure = null,
        string? userConfigDirectory = null,
        string? exeDirectory = null,
        string? localAppDataDirectory = null,
        Func<string, bool>? isDirectoryWritable = null)
    {
        var builder = options is null
            ? WebApplication.CreateBuilder(args)
            : WebApplication.CreateBuilder(options);

        var effectiveUserConfigDir = ServerPaths.GetConfigDirectory(userConfigDirectory);
        var effectiveExeDir = !string.IsNullOrWhiteSpace(exeDirectory)
            ? exeDirectory
            : !string.IsNullOrWhiteSpace(options?.ContentRootPath)
                ? options.ContentRootPath
                : AppContext.BaseDirectory;
        var extraExeSettingsDir = PathsEqual(effectiveExeDir, builder.Environment.ContentRootPath)
            ? null
            : effectiveExeDir;

        // Kolejność: appsettings.json -> %APPDATA%\MusicSync\appsettings.Local.json -> plik obok exe / katalog roboczy.
        builder.Configuration.AddLocalMusicSyncSettings(null, effectiveUserConfigDir, extraExeSettingsDir);
        configure?.Invoke(builder);

        var serverOptions = builder.Configuration.GetSection(ServerOptions.SectionName).Get<ServerOptions>() ?? new ServerOptions();
        if (serverOptions.Port is > 0)
        {
            // Telefon łączy się przez sieć LAN, więc serwer nasłuchuje na wszystkich interfejsach.
            builder.WebHost.UseUrls($"http://0.0.0.0:{serverOptions.Port.Value}");
        }

        builder.Services.AddMusicSyncServerOptions(builder.Configuration);
        builder.Services.PostConfigure<ServerOptions>(opts =>
        {
            if (string.IsNullOrWhiteSpace(builder.Configuration[$"{ServerOptions.SectionName}:{nameof(ServerOptions.WorkDirectory)}"]))
            {
                opts.WorkDirectory = ServerPaths.ResolveDefaultWorkDirectory(effectiveExeDir, localAppDataDirectory, isDirectoryWritable);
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
                        isDirectoryWritable);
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
        // Świeża instalacja: brakujące yt-dlp, FFmpeg i spotDL pobierane w tle po starcie (Tools:DownloadMissingOnStartup).
        builder.Services.AddSingleton(sp => new ToolBootstrapperStartupService(
            sp.GetRequiredService<ToolBootstrapper>(),
            sp.GetRequiredService<IOptions<ToolBootstrapperOptions>>().Value,
            sp.GetRequiredService<ILogger<ToolBootstrapperStartupService>>()));
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ToolBootstrapperStartupService>());
        builder.Services.AddSingleton<ToolUpdateService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ToolUpdateService>());
        builder.Services.AddSingleton<ToolAutoUpdateScheduler>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ToolAutoUpdateScheduler>());
        builder.Services.AddSingleton<IEngineAvailabilityProbe, ToolEngineAvailabilityProbe>();
        builder.Services.AddMusicSyncJobQueue();
        // Bezpiecznik: zadania, których telefon nie usunął, znikają z dysku po JobCleanup:MaxAgeHours (domyślnie 24 h).
        builder.Services.AddJobCleanup(builder.Configuration);

        // Silnik 1 (spotDL) jest domyślnym silnikiem serwera: obsługuje zadania z "engine": "spotDl".
        // Sekcja SpotDl w appsettings(.Local).json może nadpisać program i FFmpeg; bez niej używane są
        // spotdl/FFmpeg z katalogu tools/ (jeśli tam są), a w przeciwnym razie z PATH. Ścieżki są
        // ustalane przy każdym zadaniu, bo narzędzia mogą zostać pobrane w tle już po starcie.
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

        // Odczyt aktualnego składu playlisty (spotdl save) dla aktualizacji żywych playlist na telefonie.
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
            sp.GetRequiredService<ILogger<PlaylistSnapshotService>>()));
        builder.Services.AddSingleton(sp => new JobQueueOptions
        {
            DownloadsDirectory = sp.GetRequiredService<IOptions<ServerOptions>>().Value.WorkDirectory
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

        app.UseMiddleware<ApiKeyMiddleware>();
        app.MapHealthEndpoints();
        app.MapJobsEndpoints();
        app.MapToolsEndpoints();
        app.MapPlaylistsEndpoints();

        return app;
    }

    // Te same lokalizacje w tools/, w których ToolBootstrapper wykrywa narzędzia, są używane przez
    // SpotDlToolPathResolver przy starcie każdego zadania — nie zamrażamy ich w opcjach singletona.

    private static bool PathsEqual(string left, string right) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            StringComparison.OrdinalIgnoreCase);
}
