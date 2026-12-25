namespace MusicSync.PcServer.Services;

/// <summary>
/// Keeps downloads and tool updates apart: a download never runs while yt-dlp or spotDL is being replaced. Whoever asks
/// first goes first, so an update asked for during a download runs before the next job in the queue.
/// </summary>
public sealed class ToolUseGate : IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    /// <summary>Waits for the tools; dispose the result to let the next one use them.</summary>
    public async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Lease(_semaphore);
    }

    public void Dispose() => _semaphore.Dispose();

    private sealed class Lease(SemaphoreSlim semaphore) : IDisposable
    {
        private SemaphoreSlim? _semaphore = semaphore;

        public void Dispose() => Interlocked.Exchange(ref _semaphore, null)?.Release();
    }
}

/// <summary>
/// Whether this server may update yt-dlp and spotDL itself. On Linux they come from the container image or the system,
/// unless the owner turned the automatic update on (<c>Tools:AutoUpdate:Enabled</c>).
/// </summary>
public sealed record ToolUpdatePolicy(bool CanUpdate)
{
    public static ToolUpdatePolicy Create(bool isWindows, ToolAutoUpdateOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new ToolUpdatePolicy(isWindows || options.Enabled);
    }
}
