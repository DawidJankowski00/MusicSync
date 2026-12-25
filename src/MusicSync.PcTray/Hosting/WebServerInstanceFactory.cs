using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

namespace MusicSync.PcTray.Hosting;

/// <summary>
/// Buduje prawdziwy serwer PC tą samą metodą co program konsolowy (<c>Program.BuildApp</c> z MusicSync.PcServer),
/// z katalogiem programu jako content root i logiem do pliku zamiast konsoli.
/// </summary>
public sealed class WebServerInstanceFactory : IServerInstanceFactory
{
    private readonly ILoggerProvider _loggerProvider;
    private readonly string _contentRoot;
    private readonly string? _userConfigDirectory;
    private readonly Action<WebApplicationBuilder>? _configure;

    /// <param name="loggerProvider">Log do pliku; nie jest zwalniany razem z hostem, bo przeżywa restarty.</param>
    /// <param name="contentRoot">Katalog z appsettings.json serwera (domyślnie katalog programu).</param>
    /// <param name="userConfigDirectory">Katalog konfiguracji użytkownika; null = %APPDATA%\MusicSync.</param>
    /// <param name="configure">Dodatkowa konfiguracja hosta (testy: port 0, katalogi tymczasowe).</param>
    public WebServerInstanceFactory(
        ILoggerProvider loggerProvider,
        string? contentRoot = null,
        string? userConfigDirectory = null,
        Action<WebApplicationBuilder>? configure = null)
    {
        _loggerProvider = loggerProvider ?? throw new ArgumentNullException(nameof(loggerProvider));
        _contentRoot = contentRoot ?? AppContext.BaseDirectory;
        _userConfigDirectory = userConfigDirectory;
        _configure = configure;
    }

    public IServerInstance Create()
    {
        var options = new WebApplicationOptions
        {
            Args = [],
            ContentRootPath = _contentRoot,
            // Nazwa aplikacji serwera, nie programu w zasobniku: tak samo jak przy starcie z konsoli.
            ApplicationName = typeof(global::Program).Assembly.GetName().Name
        };

        var app = global::Program.BuildApp(
            [],
            options,
            builder =>
            {
                // Program w zasobniku nie ma konsoli: cały log serwera idzie do pliku.
                builder.Logging.ClearProviders();
                builder.Logging.AddProvider(new NonDisposingLoggerProvider(_loggerProvider));
                _configure?.Invoke(builder);
            },
            userConfigDirectory: _userConfigDirectory);

        return new WebServerInstance(app);
    }

    private sealed class WebServerInstance(WebApplication app) : IServerInstance
    {
        public IReadOnlyList<string> Addresses => app.Urls.ToArray();

        public int ActiveJobCount => app.Services.GetRequiredService<JobStateStore>()
            .ListAll()
            .Count(job => job.Status is JobStatus.Queued or JobStatus.Running);

        public Task StartAsync(CancellationToken cancellationToken) => app.StartAsync(cancellationToken);

        public Task StopAsync(CancellationToken cancellationToken) => app.StopAsync(cancellationToken);

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }

    /// <summary>Host zwalnia swoich dostawców logów przy zamknięciu; plik logu ma działać dalej po restarcie.</summary>
    private sealed class NonDisposingLoggerProvider(ILoggerProvider inner) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => inner.CreateLogger(categoryName);

        public void Dispose()
        {
        }
    }
}
