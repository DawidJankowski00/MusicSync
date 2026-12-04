using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MusicSync.Shared;

namespace MusicSync.PcServer.Services;

/// <summary>Stan odczytu składu playlisty widziany przez endpoint.</summary>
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
/// Odczyt składu playlisty trwa od kilkudziesięciu sekund do kilku minut (spotDL i dławienie Spotify),
/// czyli dłużej niż limit żądania HTTP w telefonie. Dlatego odczyt idzie w tle, a endpoint odpowiada od razu:
/// „w toku”, gotowy skład z pamięci albo błąd. Odczyty idą po jednym (wspólny limit zapytań do Spotify),
/// gotowy wynik jest pamiętany <see cref="PlaylistSnapshotOptions.CacheDuration"/>, a błąd
/// <see cref="PlaylistSnapshotOptions.FailureCacheDuration"/>.
/// </summary>
public sealed class PlaylistSnapshotService : IDisposable
{
    private readonly IPlaylistReader _reader;
    private readonly PlaylistSnapshotOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<PlaylistSnapshotService> _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _oneReadAtATime = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();

    // Token pobrany raz: odczyt w tle nie sięga do _shutdown po Dispose (ObjectDisposedException).
    private readonly CancellationToken _shutdownToken;

    public PlaylistSnapshotService(
        IPlaylistReader reader,
        PlaylistSnapshotOptions options,
        TimeProvider? timeProvider = null,
        ILogger<PlaylistSnapshotService>? logger = null)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<PlaylistSnapshotService>.Instance;
        _shutdownToken = _shutdown.Token;

        if (_options.ReadTimeout <= TimeSpan.Zero || _options.CacheDuration <= TimeSpan.Zero ||
            _options.FailureCacheDuration <= TimeSpan.Zero)
        {
            throw new ArgumentException(
                "PlaylistSnapshot:ReadTimeoutMinutes, CacheMinutes i FailureCacheSeconds muszą być dodatnie (telefon odbiera wynik kolejnym zapytaniem, więc wynik i błąd muszą chwilę poczekać).",
                nameof(options));
        }
    }

    /// <summary>
    /// Zwraca stan odczytu playlisty; gdy nie ma świeżego wyniku ani trwającego odczytu, uruchamia nowy w tle.
    /// </summary>
    /// <param name="canonicalUrl">Adres z <see cref="PlaylistSnapshotParser.TryGetCanonicalPlaylistUrl"/>.</param>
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
            running.Task = Task.Run(() => ReadAndStoreAsync(canonicalUrl), CancellationToken.None);
            return running.Result;
        }
    }

    /// <summary>Zadanie trwającego (lub ostatniego) odczytu danego adresu; służy testom i diagnostyce.</summary>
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
                var snapshot = await _reader.ReadAsync(canonicalUrl, _shutdownToken).ConfigureAwait(false);
                result = new PlaylistSnapshotResult(PlaylistSnapshotState.Ready, snapshot);
                _logger.LogInformation(
                    "Odczytano skład playlisty {Url}: {Count} utworów.", canonicalUrl, snapshot.Tracks.Count);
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
            _logger.LogError(ex, "Nieoczekiwany błąd odczytu playlisty {Url}.", canonicalUrl);
            result = new PlaylistSnapshotResult(PlaylistSnapshotState.Failed, Error: "Nieoczekiwany błąd serwera przy odczycie playlisty.");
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
