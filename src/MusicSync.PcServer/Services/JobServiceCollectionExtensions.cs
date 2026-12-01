using Microsoft.Extensions.DependencyInjection;
using MusicSync.PcServer.Providers;
using MusicSync.Shared;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Rejestracja kolejki zadań i silników pobierania (Keyed Services) w kontenerze DI.
/// </summary>
public static class JobServiceCollectionExtensions
{
    public static IServiceCollection AddMusicSyncJobQueue(
        this IServiceCollection services,
        Action<JobQueueOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new JobQueueOptions();
        configure?.Invoke(options);

        services.AddSingleton(options);
        services.AddSingleton<JobStateStore>();
        services.AddSingleton<JobQueueService>();
        services.AddHostedService(sp => sp.GetRequiredService<JobQueueService>());

        return services;
    }

    public static IServiceCollection AddDownloadProvider<TProvider>(
        this IServiceCollection services,
        DownloadEngine engine)
        where TProvider : class, IDownloadProvider
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddKeyedSingleton<IDownloadProvider, TProvider>(engine);
        return services;
    }

    public static IServiceCollection AddDownloadProvider(
        this IServiceCollection services,
        DownloadEngine engine,
        IDownloadProvider instance)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(instance);
        services.AddKeyedSingleton<IDownloadProvider>(engine, (_, _) => instance);
        return services;
    }
}
