using MusicSync.Shared;

namespace MusicSync.PcServer.Providers;

/// <summary>
/// Bieżący postęp pobierania raportowany przez implementację <see cref="IDownloadProvider"/>.
/// </summary>
public sealed record DownloadProgress(
    int TotalFiles,
    int ReadyFiles,
    string LastMessage);

/// <summary>
/// Końcowy wynik działania silnika pobierania dla pojedynczego zadania.
/// </summary>
public enum DownloadOutcome
{
    Completed,
    PartiallyCompleted,
    Failed
}

/// <summary>
/// Podsumowanie wykonania zadania zwrócone przez <see cref="IDownloadProvider"/>.
/// </summary>
public sealed record DownloadResult(
    DownloadOutcome Outcome,
    int TotalFiles,
    string LastMessage);

/// <summary>
/// Wspólny kontrakt silników pobierania (wzorzec Strategy) rejestrowanych jako keyed services.
/// </summary>
public interface IDownloadProvider
{
    DownloadEngine Engine { get; }

    Task<DownloadResult> DownloadAsync(
        string url,
        string outputDirectory,
        string audioFormat,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
