using Microsoft.Extensions.Options;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Endpoints;
using MusicSync.PcServer.Endpoints.Health;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

var builder = WebApplication.CreateBuilder(args);

// appsettings.Local.json (sekrety, ignorowany w gicie) ma pierwszeństwo przed appsettings.json.
builder.Configuration.AddLocalMusicSyncSettings();

var serverOptions = builder.Configuration.GetSection(ServerOptions.SectionName).Get<ServerOptions>() ?? new ServerOptions();
if (serverOptions.Port is > 0)
{
    // Telefon łączy się przez sieć LAN, więc serwer nasłuchuje na wszystkich interfejsach.
    builder.WebHost.UseUrls($"http://0.0.0.0:{serverOptions.Port.Value}");
}

builder.Services
    .AddOptions<ServerOptions>()
    .Bind(builder.Configuration.GetSection(ServerOptions.SectionName))
    .Validate(o => !string.IsNullOrWhiteSpace(o.ApiKey), ServerOptions.MissingApiKeyMessage)
    .Validate(o => o.EngineProbeTimeoutSeconds > 0, "Server:EngineProbeTimeoutSeconds musi być liczbą dodatnią.")
    .ValidateOnStart();

builder.Services
    .AddOptions<ToolBootstrapperOptions>()
    .Bind(builder.Configuration.GetSection("Tools"));

builder.Services
    .AddOptions<ToolAutoUpdateOptions>()
    .Bind(builder.Configuration.GetSection(ToolAutoUpdateOptions.SectionName))
    .Validate(
        o => double.IsFinite(o.IntervalMinutes) && o.IntervalMinutes > 0,
        "Tools:AutoUpdate:IntervalMinutes musi być liczbą dodatnią (domyślnie 1440 = 24 h).")
    .Validate(
        o => double.IsFinite(o.StartupDelayMinutes) && o.StartupDelayMinutes >= 0,
        "Tools:AutoUpdate:StartupDelayMinutes nie może być liczbą ujemną.")
    .ValidateOnStart();

builder.Services.AddSpotifyDirect(builder.Configuration);

builder.Services.AddHttpClient();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IToolProcessRunner, SystemToolProcessRunner>();
builder.Services.AddSingleton(sp => new ToolBootstrapper(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient(),
    sp.GetRequiredService<IOptions<ToolBootstrapperOptions>>().Value,
    sp.GetRequiredService<IToolProcessRunner>(),
    sp.GetRequiredService<ILogger<ToolBootstrapper>>()));
builder.Services.AddSingleton<IToolUpdateRunner>(sp => sp.GetRequiredService<ToolBootstrapper>());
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
// spotdl/FFmpeg z katalogu tools/ (jeśli tam są), a w przeciwnym razie z PATH.
builder.Services.AddSingleton(sp =>
{
    var section = sp.GetRequiredService<IConfiguration>().GetSection("SpotDl");
    var options = section.Get<SpotDlProviderOptions>() ?? new SpotDlProviderOptions();
    var toolsDirectory = sp.GetRequiredService<IOptions<ToolBootstrapperOptions>>().Value.ToolsDirectory;
    ApplyLocalToolDefaults(options, section, toolsDirectory);
    return options;
});
builder.Services.AddKeyedSingleton<IDownloadProvider>(DownloadEngine.SpotDl, (sp, _) =>
    new SpotDlProvider(
        sp.GetRequiredService<SpotDlProviderOptions>(),
        new ProcessRunner(),
        sp.GetRequiredService<ILogger<SpotDlProvider>>()));

// Odczyt aktualnego składu playlisty (spotdl save) dla aktualizacji żywych playlist na telefonie.
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<IConfiguration>().GetSection(PlaylistSnapshotOptions.SectionName).Get<PlaylistSnapshotOptions>()
    ?? new PlaylistSnapshotOptions());
builder.Services.AddSingleton<IPlaylistReader>(sp => new PlaylistReader(
    sp.GetRequiredService<SpotDlProviderOptions>(),
    sp.GetRequiredService<PlaylistSnapshotOptions>(),
    new ProcessRunner(),
    sp.GetRequiredService<ILogger<PlaylistReader>>()));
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
builder.Services.ConfigureHttpJsonOptions(options =>
{
    var contract = MusicSyncJson.CreateOptions();
    options.SerializerOptions.PropertyNamingPolicy = contract.PropertyNamingPolicy;
    options.SerializerOptions.PropertyNameCaseInsensitive = contract.PropertyNameCaseInsensitive;
    options.SerializerOptions.RespectNullableAnnotations = contract.RespectNullableAnnotations;
    options.SerializerOptions.RespectRequiredConstructorParameters = contract.RespectRequiredConstructorParameters;
    foreach (var converter in contract.Converters)
    {
        options.SerializerOptions.Converters.Add(converter);
    }
});

var app = builder.Build();

app.UseMiddleware<ApiKeyMiddleware>();
app.MapHealthEndpoints();
app.MapJobsEndpoints();
app.MapToolsEndpoints();
app.MapPlaylistsEndpoints();

app.Run();

// Te same lokalizacje w tools/, w których ToolBootstrapper wykrywa narzędzia (GET /api/health),
// żeby serwer zgłaszający spotDL jako dostępny uruchamiał właśnie te programy.
static void ApplyLocalToolDefaults(SpotDlProviderOptions options, IConfigurationSection section, string toolsDirectory)
{
    if (string.IsNullOrWhiteSpace(section[nameof(SpotDlProviderOptions.ExecutablePath)]) &&
        FirstExisting(toolsDirectory, "spotdl.exe", "spotdl") is { } spotDl)
    {
        options.ExecutablePath = spotDl;
    }

    if (string.IsNullOrWhiteSpace(options.FfmpegPath))
    {
        options.FfmpegPath = FirstExisting(
            toolsDirectory,
            "ffmpeg.exe",
            Path.Combine("ffmpeg", "bin", "ffmpeg.exe"),
            Path.Combine("ffmpeg", "ffmpeg.exe"),
            "ffmpeg",
            Path.Combine("ffmpeg", "bin", "ffmpeg"));
    }
}

static string? FirstExisting(string directory, params string[] relativePaths) =>
    relativePaths.Select(relative => Path.Combine(directory, relative)).FirstOrDefault(File.Exists);
