namespace MusicSync.PcServer.Services;

/// <summary>What somebody needs yt-dlp and spotDL for.</summary>
public enum ToolUse
{
    /// <summary>A job of the download queue.</summary>
    Download,

    /// <summary>Reading the contents of a playlist.</summary>
    PlaylistRead,

    /// <summary>Replacing the tools with newer ones; nothing else may use them then.</summary>
    Update
}

/// <summary>
/// Keeps every use of yt-dlp and spotDL apart from their update. Downloads and playlist reads run next to each other; an
/// update waits for them and runs alone, before the next job of the queue.
/// </summary>
public sealed class ToolUseGate
{
    private readonly Lock _gate = new();
    private readonly LinkedList<Waiter> _waiting = [];
    private readonly int[] _active = new int[Enum.GetValues<ToolUse>().Length];

    /// <summary>Waits for the tools; dispose the result to let the next one use them.</summary>
    public async Task<IDisposable> EnterAsync(ToolUse use, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var waiter = new Waiter(use);
        lock (_gate)
        {
            _waiting.AddLast(waiter);
            LetIn();
        }

        using var registration = cancellationToken.Register(() => Cancel(waiter, cancellationToken));
        return await waiter.Entered.Task.ConfigureAwait(false);
    }

    private bool MayEnter(ToolUse use)
    {
        if (_active[(int)ToolUse.Update] > 0)
        {
            return false;
        }

        var downloading = _active[(int)ToolUse.Download] > 0;
        return use switch
        {
            ToolUse.Update => !downloading && _active[(int)ToolUse.PlaylistRead] == 0,
            ToolUse.Download => !IsUpdateWaiting(),
            // A download can take hours and the update waits for it anyway, so reads go on until it ends. Without a
            // download the update goes first, or reads one after another would put it off for good.
            _ => downloading || !IsUpdateWaiting()
        };
    }

    private bool IsUpdateWaiting() => _waiting.Any(waiter => waiter.Use == ToolUse.Update);

    /// <summary>Lets in everybody who may enter now, in the order they came. Call under the lock.</summary>
    private void LetIn()
    {
        for (var node = _waiting.First; node is not null;)
        {
            var next = node.Next;
            if (MayEnter(node.Value.Use))
            {
                _waiting.Remove(node);
                _active[(int)node.Value.Use]++;
                node.Value.Entered.SetResult(new Lease(this, node.Value.Use));
                // Its entry can open the way for somebody who came earlier.
                next = _waiting.First;
            }

            node = next;
        }
    }

    private void Leave(ToolUse use)
    {
        lock (_gate)
        {
            _active[(int)use]--;
            LetIn();
        }
    }

    private void Cancel(Waiter waiter, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            // Not in the list: it got the tools at the same moment, and gives them back itself.
            if (_waiting.Remove(waiter))
            {
                waiter.Entered.SetCanceled(cancellationToken);
                LetIn();
            }
        }
    }

    private sealed class Waiter(ToolUse use)
    {
        public ToolUse Use { get; } = use;

        public TaskCompletionSource<IDisposable> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Lease(ToolUseGate gate, ToolUse use) : IDisposable
    {
        private ToolUseGate? _gate = gate;

        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Leave(use);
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
