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

builder.Services.AddSpotifyDirect(builder.Configuration);

builder.Services.AddHttpClient();
builder.Services.AddSingleton<IToolProcessRunner, SystemToolProcessRunner>();
builder.Services.AddSingleton(sp => new ToolBootstrapper(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient(),
    sp.GetRequiredService<IOptions<ToolBootstrapperOptions>>().Value,
    sp.GetRequiredService<IToolProcessRunner>(),
    sp.GetRequiredService<ILogger<ToolBootstrapper>>()));
builder.Services.AddSingleton<IEngineAvailabilityProbe, ToolEngineAvailabilityProbe>();
builder.Services.AddMusicSyncJobQueue();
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

app.Run();
