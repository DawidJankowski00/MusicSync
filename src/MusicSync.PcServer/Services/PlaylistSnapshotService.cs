using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MusicSync.Shared;

using MusicSync.PcServer.Localization;
using MusicSync.PcServer.Resources;

namespace MusicSync.PcServer.Services;

/// <summary>State of a playlist read as the endpoint sees it.</summary>
public enum PlaylistSnapshotState
{
    Running,
    Ready,
    Failed
}

/// <summary>Wynik <see cref="PlaylistSnapshotService.GetOrStart"/>.</summary>
public sealed record PlaylistSnapshotResult(
    PlaylistSnapshotState State,
    PlaylistSnapshotResponse? Snapshot = null,
    string? Error = null);

/// <summary>
/// Reading playlist contents takes from tens of seconds to a few minutes (spotDL and Spotify throttling),
/// longer than the phone's HTTP request timeout. So the read runs in the background and the endpoint answers at once:
/// "in progress", ready contents from memory, or an error. Reads run one at a time (a shared limit of Spotify requests),
/// a ready result is remembered for <see cref="PlaylistSnapshotOptions.CacheDuration"/>, and an error
/// <see cref="PlaylistSnapshotOptions.FailureCacheDuration"/>.
/// </summary>
public sealed class PlaylistSnapshotService : IDisposable
{
    private readonly IPlaylistReader _reader;
    private readonly PlaylistSnapshotOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<PlaylistSnapshotService> _logger;
    private readonly ToolUseGate _toolUse;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _oneReadAtATime = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();

    // Token taken once: the background read does not touch _shutdown after Dispose (ObjectDisposedException).
    private readonly CancellationToken _shutdownToken;

    public PlaylistSnapshotService(
        IPlaylistReader reader,
        PlaylistSnapshotOptions options,
        TimeProvider? timeProvider = null,
        ILogger<PlaylistSnapshotService>? logger = null,
        ToolUseGate? toolUse = null)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<PlaylistSnapshotService>.Instance;
        _toolUse = toolUse ?? new ToolUseGate();
        _shutdownToken = _shutdown.Token;

        if (_options.ReadTimeout <= TimeSpan.Zero || _options.CacheDuration <= TimeSpan.Zero ||
            _options.FailureCacheDuration <= TimeSpan.Zero)
        {
            throw new ArgumentException(
                "PlaylistSnapshot:ReadTimeoutMinutes, CacheMinutes and FailureCacheSeconds must be positive (the phone gets the result with a later request, so the result and the error must wait a while).",
                nameof(options));
        }
    }

    /// <summary>
    /// Returns the state of a playlist read; when there is no fresh result and no read in progress, starts a new one in the background.
    /// </summary>
    /// <param name="canonicalUrl">Address from <see cref="PlaylistSnapshotParser.TryGetCanonicalPlaylistUrl"/>.</param>
    public PlaylistSnapshotResult GetOrStart(string canonicalUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalUrl);
        ObjectDisposedException.ThrowIf(_shutdown.IsCancellationRequested, this);

        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (_entries.TryGetValue(canonicalUrl, out var entry))
            {
                if (entry.Result.State == PlaylistSnapshotState.Running || now < entry.ExpiresAt)
                {
                    return entry.Result;
                }
            }

            var running = new Entry(new PlaylistSnapshotResult(PlaylistSnapshotState.Running), DateTimeOffset.MaxValue)
            {
                Task = Task.CompletedTask
            };
            _entries[canonicalUrl] = running;
            // The error text of this read is cached for every caller, in the language of the phone that started it.
            var culture = ServerCulture.Current;
            running.Task = Task.Run(
                async () =>
                {
                    using var language = ServerCulture.Use(culture);
                    await ReadAndStoreAsync(canonicalUrl).ConfigureAwait(false);
                },
                CancellationToken.None);
            return running.Result;
        }
    }

    /// <summary>Task of the running (or last) read of the address; for tests and diagnostics.</summary>
    public Task WhenSettledAsync(string canonicalUrl)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(canonicalUrl, out var entry) ? entry.Task : Task.CompletedTask;
        }
    }

    public void Dispose()
    {
        if (!_shutdown.IsCancellationRequested)
        {
            _shutdown.Cancel();
        }

        _shutdown.Dispose();
    }

    private async Task ReadAndStoreAsync(string canonicalUrl)
    {
        PlaylistSnapshotResult result;
        try
        {
            await _oneReadAtATime.WaitAsync(_shutdownToken).ConfigureAwait(false);
            try
            {
                // Not while a tools update replaces spotDL. The phone keeps asking meanwhile, longer than an update may take.
                using var tools = await _toolUse.EnterAsync(ToolUse.PlaylistRead, _shutdownToken).ConfigureAwait(false);
                var snapshot = await _reader.ReadAsync(canonicalUrl, _shutdownToken).ConfigureAwait(false);
                result = new PlaylistSnapshotResult(PlaylistSnapshotState.Ready, snapshot);
                _logger.LogInformation(
                    "Read playlist {Url}: {Count} tracks.", canonicalUrl, snapshot.Tracks.Count);
            }
            finally
            {
                _oneReadAtATime.Release();
            }
        }
        catch (PlaylistReadException ex)
        {
            result = new PlaylistSnapshotResult(PlaylistSnapshotState.Failed, Error: ex.Message);
        }
        catch (OperationCanceledException) when (_shutdownToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while reading playlist {Url}.", canonicalUrl);
            result = new PlaylistSnapshotResult(PlaylistSnapshotState.Failed, Error: ServerMessages.SnapshotUnexpectedError);
        }

        lock (_gate)
        {
            var keep = result.State == PlaylistSnapshotState.Ready ? _options.CacheDuration : _options.FailureCacheDuration;
            var task = _entries.TryGetValue(canonicalUrl, out var current) ? current.Task : Task.CompletedTask;
            _entries[canonicalUrl] = new Entry(result, _time.GetUtcNow() + keep) { Task = task };
            RemoveExpired(_time.GetUtcNow());
        }
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        foreach (var key in _entries
                     .Where(e => e.Value.Result.State != PlaylistSnapshotState.Running && now >= e.Value.ExpiresAt)
                     .Select(e => e.Key)
                     .ToList())
        {
            _entries.Remove(key);
        }
    }

    private sealed record Entry(PlaylistSnapshotResult Result, DateTimeOffset ExpiresAt)
    {
        public Task Task { get; set; } = Task.CompletedTask;
    }
}
