namespace MusicSync.PcServer.Services;

/// <summary>
/// Settings of the job queue, the working folder of the downloaded files and the time limits of a job.
/// </summary>
public sealed class JobQueueOptions
{
    /// <summary>Configuration section with <see cref="NoProgressMinutes"/> and <see cref="MaxHours"/>.</summary>
    public const string LimitsSectionName = "JobLimits";

    public string DownloadsDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "downloads");

    public int QueueCapacity { get; set; } = 100;

    /// <summary>
    /// A running job that for this many minutes neither writes a line nor changes a file is stopped; 0 turns the limit off.
    /// spotDL can stay silent for several minutes while Spotify throttles its reads (reading a playlist alone may take
    /// <see cref="PlaylistSnapshotOptions.ReadTimeoutMinutes"/>), and Spotify Direct waits only seconds between tracks.
    /// </summary>
    public double NoProgressMinutes { get; set; } = 30;

    /// <summary>
    /// A job is stopped after this many hours even if it still makes progress; 0 turns the limit off.
    /// About 1000 tracks of a minute each take 17 hours.
    /// </summary>
    public double MaxHours { get; set; } = 24;

    /// <summary>How often a running job is checked.</summary>
    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a stopped engine gets to end before the queue goes on without it.</summary>
    public TimeSpan StopGrace { get; set; } = TimeSpan.FromSeconds(30);

    internal void ValidateLimits()
    {
        if (!IsValid(NoProgressMinutes) || !IsValid(MaxHours))
        {
            throw new ArgumentException(
                $"{LimitsSectionName}:{nameof(NoProgressMinutes)} and {LimitsSectionName}:{nameof(MaxHours)} must be 0 (no limit) or a positive number.");
        }

        if (CheckInterval <= TimeSpan.Zero || StopGrace <= TimeSpan.Zero)
        {
            throw new ArgumentException($"{nameof(CheckInterval)} and {nameof(StopGrace)} must be positive.");
        }

        static bool IsValid(double value) => double.IsFinite(value) && value is >= 0 and <= 1_000_000;
    }
}
