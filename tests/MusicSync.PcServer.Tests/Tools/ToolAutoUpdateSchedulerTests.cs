using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.Tools;

/// <summary>
/// Automatyczna aktualizacja narzędzi (MS-37): harmonogram oparty o <see cref="TimeProvider"/>,
/// odkładanie przy zadaniu w kolejce, brak dublowania ręcznego przebiegu i odporność na błędy narzędzi.
/// </summary>
public sealed class ToolAutoUpdateSchedulerTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(60);
    private static readonly TimeSpan QueuePoll = TimeSpan.FromSeconds(30);

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "musicsync-tool-auto-update-tests-" + Guid.NewGuid().ToString("N"));

    private readonly ManualTimeProvider _time = new(Start);
    private readonly FakeToolUpdateRunner _runner = new();
    private readonly RecordingLogger<ToolUpdateService> _updatesLog = new();
    private readonly RecordingLogger<ToolAutoUpdateScheduler> _schedulerLog = new();
    private readonly JobStateStore _store = new();
    private ServiceProvider? _serviceProvider;
    private ToolUpdateService? _updates;
    private ToolAutoUpdateScheduler? _scheduler;
    private CancellationTokenSource? _runningJob;

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_scheduler is not null)
        {
            await StopAsync(_scheduler);
        }

        if (_updates is not null)
        {
            await StopAsync(_updates);
        }

        _runningJob?.Dispose();
        _serviceProvider?.Dispose();

        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task Automatic_run_starts_after_startup_delay_and_repeats_every_interval()
    {
        await StartAsync();

        await WaitUntilAsync(
            () => _updates!.GetStatus().NextAutomaticRunAtUtc is not null,
            "Harmonogram nie wyznaczył pierwszego przebiegu.");
        Assert.Equal(Start + StartupDelay, _updates!.GetStatus().NextAutomaticRunAtUtc);
        await WaitForPendingTimerAsync();
        Assert.Equal(0, _runner.Calls);

        _time.Advance(StartupDelay - TimeSpan.FromMinutes(1));
        await Task.Delay(100);
        Assert.Equal(0, _runner.Calls);

        _time.Advance(TimeSpan.FromMinutes(1));
        await _runner.WaitForCallsAsync(1);
        await WaitForCompletedRunAsync();

        var first = _updates.GetStatus();
        Assert.True(first.Automatic);
        Assert.True(first.Succeeded);
        Assert.Equal(Start + StartupDelay + Interval, first.NextAutomaticRunAtUtc);
        Assert.Contains(_schedulerLog.Messages, m => m.Contains("Zlecono automatyczną", StringComparison.Ordinal));

        // Kolejny przebieg dopiero po pełnym odstępie, nie wcześniej.
        await WaitForPendingTimerAsync();
        _time.Advance(Interval - TimeSpan.FromMinutes(1));
        await Task.Delay(100);
        Assert.Equal(1, _runner.Calls);

        _time.Advance(TimeSpan.FromMinutes(1));
        await _runner.WaitForCallsAsync(2);
        await WaitForCompletedRunAsync();
        Assert.True(_updates.GetStatus().Automatic);
    }

    [Fact]
    public async Task Disabled_schedule_never_runs_and_reports_no_next_date()
    {
        await StartAsync(new ToolAutoUpdateOptions
        {
            Enabled = false,
            IntervalMinutes = Interval.TotalMinutes,
            StartupDelayMinutes = StartupDelay.TotalMinutes
        });

        Assert.Null(_updates!.GetStatus().NextAutomaticRunAtUtc);
        await WaitUntilAsync(
            () => _schedulerLog.Messages.Any(m => m.Contains("wyłączona", StringComparison.Ordinal)),
            "Harmonogram nie zgłosił wyłączenia.");

        _time.Advance(TimeSpan.FromDays(3));
        await Task.Delay(100);

        Assert.Equal(0, _runner.Calls);
        Assert.Equal(ToolUpdateState.Idle, _updates.GetStatus().State);
    }

    [Fact]
    public async Task Run_is_deferred_until_the_download_queue_is_idle()
    {
        var jobId = StartRunningJob();
        await StartAsync();
        await WaitForPendingTimerAsync();

        _time.Advance(StartupDelay);
        await WaitUntilAsync(
            () => _updates!.GetStatus().NextAutomaticRunAtUtc == Start + StartupDelay + QueuePoll,
            "Harmonogram nie przesunął przebiegu na czas sprawdzania kolejki.");
        await WaitForPendingTimerAsync();

        Assert.Equal(0, _runner.Calls);
        Assert.Contains(_schedulerLog.Messages, m => m.Contains("odłożona", StringComparison.Ordinal));

        FinishJob(jobId);
        _time.Advance(QueuePoll);

        await _runner.WaitForCallsAsync(1);
        await WaitForCompletedRunAsync();
        Assert.True(_updates!.GetStatus().Automatic);
        Assert.Contains(_schedulerLog.Messages, m => m.Contains("odłożoną automatyczną", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Manual_run_in_progress_is_not_duplicated_by_the_schedule()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _runner.Gate = gate;
        _runner.GateOnlyFirstCall = true;
        await StartAsync();
        await WaitForPendingTimerAsync();

        // Ręczne POST /api/tools/update uruchamia przebieg przed terminem harmonogramu.
        var manual = _updates!.StartOrGetCurrent();
        Assert.Equal(ToolUpdateState.Running, manual.State);
        Assert.False(manual.Automatic);
        await _runner.WaitForCallsAsync(1);

        _time.Advance(StartupDelay);
        await WaitUntilAsync(
            () => _updates.GetStatus().NextAutomaticRunAtUtc == Start + StartupDelay + Interval,
            "Harmonogram nie przesunął przebiegu na kolejny odstęp.");

        Assert.Equal(1, _runner.Calls);
        Assert.Equal(Start + StartupDelay + Interval, _updates.GetStatus().NextAutomaticRunAtUtc);

        gate.SetResult();
        await WaitForCompletedRunAsync();
        await Task.Delay(100);
        Assert.Equal(1, _runner.Calls);
        Assert.False(_updates.GetStatus().Automatic);

        await WaitForPendingTimerAsync();
        _time.Advance(Interval);
        await _runner.WaitForCallsAsync(2);
        await WaitForCompletedRunAsync();
        Assert.True(_updates.GetStatus().Automatic);
    }

    [Fact]
    public async Task Failed_tool_run_is_logged_and_does_not_stop_the_schedule()
    {
        _runner.Result = FailedReport("brak sieci");
        await StartAsync();
        await WaitForPendingTimerAsync();

        _time.Advance(StartupDelay);
        await _runner.WaitForCallsAsync(1);
        await WaitForCompletedRunAsync();

        var status = _updates!.GetStatus();
        Assert.False(status.Succeeded);
        Assert.True(status.Automatic);
        Assert.Contains("brak sieci", status.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains(
            _updatesLog.Messages,
            m => m.Contains("automatyczna", StringComparison.Ordinal) && m.Contains("błędem", StringComparison.Ordinal));

        // Błąd narzędzia nie kończy harmonogramu — kolejna próba po odstępie.
        await WaitForPendingTimerAsync();
        _time.Advance(Interval);
        await _runner.WaitForCallsAsync(2);
    }

    [Fact]
    public async Task Unexpected_error_inside_the_update_does_not_stop_the_server_or_the_schedule()
    {
        _runner.ExceptionToThrow = new InvalidOperationException("boom");
        await StartAsync();
        await WaitForPendingTimerAsync();

        _time.Advance(StartupDelay);
        await _runner.WaitForCallsAsync(1);
        await WaitForCompletedRunAsync();

        var status = _updates!.GetStatus();
        Assert.False(status.Succeeded);
        Assert.Contains("boom", status.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains(
            _updatesLog.Messages,
            m => m.Contains("Nieoczekiwany błąd podczas aktualizacji", StringComparison.Ordinal));

        await WaitForPendingTimerAsync();
        _time.Advance(Interval);
        await _runner.WaitForCallsAsync(2);
    }

    private async Task StartAsync(ToolAutoUpdateOptions? options = null)
    {
        var queueOptions = new JobQueueOptions
        {
            DownloadsDirectory = Path.Combine(_root, "downloads")
        };

        _serviceProvider = new ServiceCollection().BuildServiceProvider();
        var queue = new JobQueueService(_store, _serviceProvider, queueOptions);
        _updates = new ToolUpdateService(_runner, _updatesLog);
        _scheduler = new ToolAutoUpdateScheduler(
            _updates,
            queue,
            Options.Create(options ?? new ToolAutoUpdateOptions
            {
                Enabled = true,
                IntervalMinutes = Interval.TotalMinutes,
                StartupDelayMinutes = StartupDelay.TotalMinutes
            }),
            _time,
            QueuePoll,
            _schedulerLog);

        await _updates.StartAsync(CancellationToken.None);
        await _scheduler.StartAsync(CancellationToken.None);
    }

    private Guid StartRunningJob()
    {
        var jobId = Guid.NewGuid();
        _runningJob = new CancellationTokenSource();
        _store.CreateQueued(
            jobId,
            new CreateJobRequest("https://open.spotify.com/playlist/abc", DownloadEngine.SpotDl, "mp3"),
            Path.Combine(_root, "downloads", jobId.ToString("N")));
        Assert.True(_store.TryStartRunning(jobId, _runningJob, out _, out _));
        return jobId;
    }

    private void FinishJob(Guid jobId) =>
        Assert.True(_store.TryComplete(jobId, JobStatus.Completed, 0, "gotowe", []));

    private async Task WaitForCompletedRunAsync() =>
        await WaitUntilAsync(
            () => _updates!.GetStatus().State == ToolUpdateState.Completed,
            "Aktualizacja narzędzi nie zakończyła się.");

    private async Task WaitForPendingTimerAsync() =>
        await WaitUntilAsync(
            () => _time.ScheduledTimerCount > 0,
            "Harmonogram nie oczekuje na następny przebieg.");

    private static async Task WaitUntilAsync(Func<bool> condition, string failureMessage)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException(failureMessage);
            }

            await Task.Delay(10);
        }
    }

    private static async Task StopAsync(BackgroundService service)
    {
        try
        {
            await service.StopAsync(CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            // Zatrzymanie harmonogramu/aktualizacji przerywa oczekiwanie na timer lub kanał.
        }

        service.Dispose();
    }

    private static ToolUpdateReport SuccessfulReport() => new(
        new ToolCommandResult("yt-dlp", Succeeded: true, ExitCode: 0, Output: "yt-dlp is up to date"),
        new ToolCommandResult("spotdl", Succeeded: true, ExitCode: 0, Output: "spotDL is up to date"));

    private static ToolUpdateReport FailedReport(string error) => new(
        new ToolCommandResult("yt-dlp", Succeeded: false, ExitCode: 1, Output: string.Empty, ErrorMessage: error),
        new ToolCommandResult("spotdl", Succeeded: true, ExitCode: 0, Output: "spotDL is up to date"));

    private sealed class FakeToolUpdateRunner : IToolUpdateRunner
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public ToolUpdateReport Result { get; set; } = SuccessfulReport();

        public Exception? ExceptionToThrow { get; set; }

        public TaskCompletionSource? Gate { get; set; }

        /// <summary>Gdy <c>true</c>, bramka dotyczy tylko pierwszego wywołania (kolejne idą od razu).</summary>
        public bool GateOnlyFirstCall { get; set; }

        public async Task<ToolUpdateReport> UpdateToolsAsync(CancellationToken cancellationToken = default)
        {
            var call = Interlocked.Increment(ref _calls);

            if (Gate is { } gate && (!GateOnlyFirstCall || call == 1))
            {
                await gate.Task.WaitAsync(cancellationToken);
            }

            if (ExceptionToThrow is { } exception)
            {
                throw exception;
            }

            return Result;
        }

        public async Task WaitForCallsAsync(int expected)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (Calls < expected)
            {
                if (DateTime.UtcNow >= deadline)
                {
                    throw new TimeoutException($"Oczekiwano {expected} wywołań aktualizacji, było {Calls}.");
                }

                await Task.Delay(10);
            }
        }
    }

    /// <summary>Zegar testowy: <see cref="Advance"/> uruchamia timery <see cref="Task.Delay(TimeSpan, TimeProvider, CancellationToken)"/>.</summary>
    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private readonly Lock _gate = new();
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow()
        {
            lock (_gate)
            {
                return _now;
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ArgumentNullException.ThrowIfNull(callback);

            var timer = new ManualTimer(this, callback, state);
            lock (_gate)
            {
                timer.ChangeLocked(_now, dueTime, period);
                _timers.Add(timer);
            }

            return timer;
        }

        public int ScheduledTimerCount
        {
            get
            {
                lock (_gate)
                {
                    return _timers.Count(timer => timer.Scheduled);
                }
            }
        }

        public void Advance(TimeSpan by)
        {
            List<ManualTimer> due;
            lock (_gate)
            {
                _now += by;
                due = _timers.Where(timer => timer.IsDue(_now)).ToList();
                foreach (var timer in due)
                {
                    timer.MoveNextLocked(_now);
                }

                _timers.RemoveAll(timer => !timer.Scheduled);
            }

            foreach (var timer in due)
            {
                timer.Fire();
            }
        }

        private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
        {
            private DateTimeOffset _dueAt;
            private TimeSpan _period;
            private bool _scheduled;

            public bool Scheduled => _scheduled;

            public bool IsDue(DateTimeOffset now) => _scheduled && now >= _dueAt;

            public void MoveNextLocked(DateTimeOffset now)
            {
                if (_period > TimeSpan.Zero)
                {
                    _dueAt = now + _period;
                }
                else
                {
                    _scheduled = false;
                }
            }

            public void Fire() => callback(state);

            public void ChangeLocked(DateTimeOffset now, TimeSpan dueTime, TimeSpan period)
            {
                _period = period;
                if (dueTime == Timeout.InfiniteTimeSpan)
                {
                    _scheduled = false;
                    return;
                }

                _dueAt = now + dueTime;
                _scheduled = true;
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (owner._gate)
                {
                    ChangeLocked(owner._now, dueTime, period);
                    if (_scheduled && !owner._timers.Contains(this))
                    {
                        owner._timers.Add(this);
                    }
                }

                return true;
            }

            public void Dispose()
            {
                lock (owner._gate)
                {
                    _scheduled = false;
                }
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        private readonly Lock _gate = new();
        private readonly List<string> _messages = [];

        public IReadOnlyList<string> Messages
        {
            get
            {
                lock (_gate)
                {
                    return _messages.ToList();
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_gate)
            {
                _messages.Add(formatter(state, exception));
            }
        }
    }
}
