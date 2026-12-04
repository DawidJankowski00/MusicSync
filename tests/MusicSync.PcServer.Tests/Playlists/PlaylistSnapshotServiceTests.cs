using Microsoft.Extensions.Logging;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.Playlists;

public sealed class PlaylistSnapshotServiceTests
{
    private const string OtherUrl = "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M";

    private static readonly DateTimeOffset Start = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task First_call_starts_a_read_and_reports_running_then_ready_snapshot_is_served()
    {
        var reader = new ControlledReader();
        using var service = CreateService(reader, new ManualTimeProvider(Start));

        Assert.Equal(PlaylistSnapshotState.Running, service.GetOrStart(SpotdlSaveFixtures.PlaylistUrl).State);
        // Kolejne pytanie w trakcie odczytu nie uruchamia drugiego spotdl.
        Assert.Equal(PlaylistSnapshotState.Running, service.GetOrStart(SpotdlSaveFixtures.PlaylistUrl).State);

        reader.Complete(SpotdlSaveFixtures.PlaylistUrl);
        await service.WhenSettledAsync(SpotdlSaveFixtures.PlaylistUrl).WaitAsync(TimeSpan.FromSeconds(5));

        var result = service.GetOrStart(SpotdlSaveFixtures.PlaylistUrl);
        Assert.Equal(PlaylistSnapshotState.Ready, result.State);
        Assert.Equal("Snapshot", result.Snapshot!.Name);
        Assert.Equal(1, reader.ReadCount(SpotdlSaveFixtures.PlaylistUrl));
    }

    [Fact]
    public async Task Ready_snapshot_is_reused_until_cache_expires_then_read_again()
    {
        var reader = new ControlledReader();
        var time = new ManualTimeProvider(Start);
        using var service = CreateService(reader, time, new PlaylistSnapshotOptions { CacheMinutes = 10 });

        service.GetOrStart(SpotdlSaveFixtures.PlaylistUrl);
        reader.Complete(SpotdlSaveFixtures.PlaylistUrl);
        await service.WhenSettledAsync(SpotdlSaveFixtures.PlaylistUrl).WaitAsync(TimeSpan.FromSeconds(5));

        time.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(PlaylistSnapshotState.Ready, service.GetOrStart(SpotdlSaveFixtures.PlaylistUrl).State);
        Assert.Equal(1, reader.ReadCount(SpotdlSaveFixtures.PlaylistUrl));

        time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(PlaylistSnapshotState.Running, service.GetOrStart(SpotdlSaveFixtures.PlaylistUrl).State);
        await reader.WaitForReadAsync(SpotdlSaveFixtures.PlaylistUrl, 2);
    }

    [Fact]
    public async Task Failure_is_reported_and_remembered_briefly_so_spotdl_is_not_restarted_in_a_loop()
    {
        var reader = new ControlledReader();
        var time = new ManualTimeProvider(Start);
        using var service = CreateService(reader, time, new PlaylistSnapshotOptions { FailureCacheSeconds = 60 });

        service.GetOrStart(SpotdlSaveFixtures.PlaylistUrl);
        reader.Fail(SpotdlSaveFixtures.PlaylistUrl, "Spotify nie udostępnia tej playlisty");
        await service.WhenSettledAsync(SpotdlSaveFixtures.PlaylistUrl).WaitAsync(TimeSpan.FromSeconds(5));

        var failed = service.GetOrStart(SpotdlSaveFixtures.PlaylistUrl);
        Assert.Equal(PlaylistSnapshotState.Failed, failed.State);
        Assert.Equal("Spotify nie udostępnia tej playlisty", failed.Error);

        time.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(PlaylistSnapshotState.Failed, service.GetOrStart(SpotdlSaveFixtures.PlaylistUrl).State);
        Assert.Equal(1, reader.ReadCount(SpotdlSaveFixtures.PlaylistUrl));

        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(PlaylistSnapshotState.Running, service.GetOrStart(SpotdlSaveFixtures.PlaylistUrl).State);
        await reader.WaitForReadAsync(SpotdlSaveFixtures.PlaylistUrl, 2);
    }

    [Fact]
    public async Task Unexpected_reader_error_becomes_a_generic_failure()
    {
        var reader = new ControlledReader();
        using var service = CreateService(reader, new ManualTimeProvider(Start));

        service.GetOrStart(SpotdlSaveFixtures.PlaylistUrl);
        reader.Crash(SpotdlSaveFixtures.PlaylistUrl);
        await service.WhenSettledAsync(SpotdlSaveFixtures.PlaylistUrl).WaitAsync(TimeSpan.FromSeconds(5));

        var result = service.GetOrStart(SpotdlSaveFixtures.PlaylistUrl);
        Assert.Equal(PlaylistSnapshotState.Failed, result.State);
        Assert.Equal("Nieoczekiwany błąd serwera przy odczycie playlisty.", result.Error);
    }

    [Fact]
    public async Task Only_one_playlist_is_read_at_a_time()
    {
        var reader = new ControlledReader();
        using var service = CreateService(reader, new ManualTimeProvider(Start));

        service.GetOrStart(SpotdlSaveFixtures.PlaylistUrl);
        service.GetOrStart(OtherUrl);
        await reader.WaitForReadAsync(SpotdlSaveFixtures.PlaylistUrl, 1);

        // Drugi odczyt czeka, aż pierwszy się skończy (wspólny limit zapytań do Spotify).
        await Task.Delay(200);
        Assert.Equal(0, reader.ReadCount(OtherUrl));

        reader.Complete(SpotdlSaveFixtures.PlaylistUrl);
        await reader.WaitForReadAsync(OtherUrl, 1);
        reader.Complete(OtherUrl);
        await service.WhenSettledAsync(OtherUrl).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PlaylistSnapshotState.Ready, service.GetOrStart(OtherUrl).State);
    }

    [Theory]
    [InlineData(0, 10, 60)]
    [InlineData(15, -1, 60)]
    [InlineData(15, 10, -1)]
    // Zero też odpada: wynik zniknąłby od razu, a telefon pytający ponownie dostawałby 202 w kółko.
    [InlineData(15, 0, 60)]
    [InlineData(15, 10, 0)]
    public void Invalid_options_are_rejected(double readTimeoutMinutes, double cacheMinutes, double failureSeconds)
    {
        Assert.Throws<ArgumentException>(() => new PlaylistSnapshotService(
            new ControlledReader(),
            new PlaylistSnapshotOptions
            {
                ReadTimeoutMinutes = readTimeoutMinutes,
                CacheMinutes = cacheMinutes,
                FailureCacheSeconds = failureSeconds
            }));
    }

    [Fact]
    public async Task Dispose_right_after_start_does_not_log_an_error_from_the_background_read()
    {
        // Odczyt startuje w Task.Run; Dispose tuż po GetOrStart nie może wywołać ObjectDisposedException w tle.
        var logger = new ErrorCountingLogger();
        for (var i = 0; i < 200; i++)
        {
            var service = new PlaylistSnapshotService(new ControlledReader(), new PlaylistSnapshotOptions(), logger: logger);
            service.GetOrStart(SpotdlSaveFixtures.PlaylistUrl);
            service.Dispose();
            await service.WhenSettledAsync(SpotdlSaveFixtures.PlaylistUrl).WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.Equal(0, logger.Errors);
    }

    private static PlaylistSnapshotService CreateService(
        ControlledReader reader,
        TimeProvider time,
        PlaylistSnapshotOptions? options = null) =>
        new(reader, options ?? new PlaylistSnapshotOptions(), time);

    private sealed class ErrorCountingLogger : ILogger<PlaylistSnapshotService>
    {
        private int _errors;

        public int Errors => Volatile.Read(ref _errors);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
            {
                Interlocked.Increment(ref _errors);
            }
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>Czytnik, którego odczyty kończy test (sukces, błąd odczytu albo nieoczekiwany wyjątek).</summary>
    private sealed class ControlledReader : IPlaylistReader
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, List<TaskCompletionSource<PlaylistSnapshotResponse>>> _reads = [];

        public Task<PlaylistSnapshotResponse> ReadAsync(string canonicalUrl, CancellationToken cancellationToken = default)
        {
            var tcs = new TaskCompletionSource<PlaylistSnapshotResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            lock (_gate)
            {
                if (!_reads.TryGetValue(canonicalUrl, out var list))
                {
                    _reads[canonicalUrl] = list = [];
                }

                list.Add(tcs);
            }

            return tcs.Task;
        }

        public int ReadCount(string url)
        {
            lock (_gate)
            {
                return _reads.TryGetValue(url, out var list) ? list.Count : 0;
            }
        }

        public async Task WaitForReadAsync(string url, int count)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (ReadCount(url) < count)
            {
                Assert.True(DateTime.UtcNow < deadline, $"Brak {count}. odczytu {url}");
                await Task.Delay(10);
            }
        }

        public void Complete(string url) =>
            Last(url).SetResult(new PlaylistSnapshotResponse(url, "Snapshot", []));

        public void Fail(string url, string message) => Last(url).SetException(new PlaylistReadException(message));

        public void Crash(string url) => Last(url).SetException(new InvalidOperationException("boom"));

        // Odczyt startuje w tle (Task.Run), więc czekamy, aż serwis naprawdę wywoła ReadAsync.
        private TaskCompletionSource<PlaylistSnapshotResponse> Last(string url)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (true)
            {
                lock (_gate)
                {
                    if (_reads.TryGetValue(url, out var list) && list.Count > 0 && !list[^1].Task.IsCompleted)
                    {
                        return list[^1];
                    }
                }

                Assert.True(DateTime.UtcNow < deadline, $"Brak trwającego odczytu {url}");
                Thread.Sleep(10);
            }
        }
    }
}
