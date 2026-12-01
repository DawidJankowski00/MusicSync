namespace MusicSync.PcServer.Services;

/// <summary>
/// Konfiguracja kolejki zadań i katalogu roboczego dla pobieranych plików.
/// </summary>
public sealed class JobQueueOptions
{
    public string DownloadsDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "downloads");

    public int QueueCapacity { get; set; } = 100;
}
