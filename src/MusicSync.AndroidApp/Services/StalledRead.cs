namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Reading a response body with a time limit for each read. <see cref="HttpClient.Timeout"/> covers only the headers of
/// a streamed response, so without this a connection that goes silent (Wi-Fi out of range, the PC asleep) hangs forever.
/// </summary>
public static class StalledRead
{
    /// <summary>How long one read may wait for data. A slow connection still brings some bytes in this time.</summary>
    public static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Reads like <see cref="Stream.ReadAsync(Memory{byte}, CancellationToken)"/>, but throws <see cref="TimeoutException"/>
    /// when no data comes within <paramref name="limit"/>. It does not wait for the read to end, because Android's response
    /// stream ignores the cancellation. After an exception neither the stream nor the buffer may be used again, and the
    /// response must be released with <see cref="Release"/>.
    /// </summary>
    public static async Task<int> ReadWithLimitAsync(
        this Stream source,
        byte[] buffer,
        TimeSpan limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var read = source.ReadAsync(buffer, stop.Token).AsTask();
        try
        {
            return await read.WaitAsync(limit, cancellationToken).ConfigureAwait(false);
        }
        catch when (!read.IsCompleted)
        {
            await stop.CancelAsync().ConfigureAwait(false);
            Forget(read);
            throw;
        }
    }

    /// <summary>
    /// Disposes a response together with its body stream. When the body was not read to the end, it does not wait for it:
    /// on Android closing the stream hangs as long as a read is still blocked in it.
    /// </summary>
    public static void Release(HttpResponseMessage response, bool bodyFinished)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (bodyFinished)
        {
            response.Dispose();
            return;
        }

        Forget(Task.Run(response.Dispose, CancellationToken.None));
    }

    private static void Forget(Task task) =>
        _ = task.ContinueWith(
            static finished => _ = finished.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
}
