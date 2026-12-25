using System.Globalization;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MusicSync.PcServer.Localization;
using MusicSync.PcServer.Resources;
using MusicSync.Shared;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Runs one CLI tools update. Separate, so the schedule and tests can
/// use their own implementation instead of the real <see cref="ToolBootstrapper"/>.
/// </summary>
public interface IToolUpdateRunner
{
    Task<ToolUpdateReport> UpdateToolsAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// State of the CLI tools update (<c>yt-dlp</c> and <c>spotdl</c>) running in the background.
/// </summary>
[JsonConverter(typeof(CamelCaseEnumConverter<ToolUpdateState>))]
public enum ToolUpdateState
{
    Idle,
    Running,
    Completed
}

/// <summary>
/// Snapshot of the current or last background tools update.
/// </summary>
/// <param name="WaitingForDownload">
/// The update is <see cref="ToolUpdateState.Running"/> but has not started yet, because a download uses the tools.
/// A field and not a state of its own, because older phone apps know only the three states.
/// </param>
/// <param name="ManagedOutside">
/// Nothing was run: the tools belong to the container image or the system; <paramref name="ErrorMessage"/> says what to do.
/// </param>
public sealed record ToolUpdateStatus(
    ToolUpdateState State,
    bool? Succeeded,
    ToolCommandResult? YtDlp,
    ToolCommandResult? SpotDl,
    string? ErrorMessage,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    bool? Automatic = null,
    DateTimeOffset? NextAutomaticRunAtUtc = null,
    bool? WaitingForDownload = null,
    bool? ManagedOutside = null)
{
    public static ToolUpdateStatus Idle { get; } = new(
        ToolUpdateState.Idle,
        Succeeded: null,
        YtDlp: null,
        SpotDl: null,
        ErrorMessage: null,
        StartedAtUtc: null,
        CompletedAtUtc: null);
}

/// <summary>
/// Updates the tools (<c>yt-dlp -U</c> and <c>pip install -U spotdl</c>) in the background
/// through a <see cref="Channel{T}"/>, independent of the HTTP request lifetime and client disconnects.
/// </summary>
public sealed class ToolUpdateService : BackgroundService
{
    private readonly IToolUpdateRunner _runner;
    private readonly ILogger<ToolUpdateService> _logger;
    private readonly ToolUseGate _toolUse;
    private readonly bool _canUpdate;
    private readonly Lock _gate = new();
    private readonly Channel<byte> _triggerChannel = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.DropWrite
    });

    private ToolUpdateStatus _status = ToolUpdateStatus.Idle;

    // Language of the run's texts: the phone's for a run it asked for, English for an automatic run.
    private CultureInfo _runCulture = ServerCulture.English;

    public ToolUpdateService(
        IToolUpdateRunner runner,
        ILogger<ToolUpdateService>? logger = null,
        ToolUseGate? toolUse = null,
        ToolUpdatePolicy? policy = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _logger = logger ?? NullLogger<ToolUpdateService>.Instance;
        _toolUse = toolUse ?? new ToolUseGate();
        _canUpdate = policy?.CanUpdate ?? true;
    }

    public ToolUpdateStatus GetStatus()
    {
        lock (_gate)
        {
            return _status;
        }
    }

    /// <summary>
    /// Starts an update from an HTTP request or returns the running one (never starts a second run). Where the tools are not
    /// the server's own, it starts nothing and the answer says how to update them.
    /// </summary>
    public ToolUpdateStatus StartOrGetCurrent() => _canUpdate
        ? StartOrGetCurrent(automatic: false)
        : new ToolUpdateStatus(
            ToolUpdateState.Completed,
            Succeeded: false,
            YtDlp: null,
            SpotDl: null,
            ErrorMessage: ServerMessages.ToolsManagedOutside,
            StartedAtUtc: null,
            CompletedAtUtc: null,
            Automatic: false,
            ManagedOutside: true);

    /// <summary>
    /// Starts an update from the schedule. Returns <c>false</c> when an update is already running
    /// (e.g. started by hand) — then the schedule does not start a second one.
    /// </summary>
    public bool TryStartAutomatic() => StartCore(automatic: true) is not null;

    /// <summary>Sets the date of the next automatic attempt shown in the status; <c>null</c> = turned off.</summary>
    public void SetNextAutomaticRun(DateTimeOffset? nextRunAtUtc)
    {
        lock (_gate)
        {
            _status = _status with { NextAutomaticRunAtUtc = nextRunAtUtc };
        }
    }

    private ToolUpdateStatus StartOrGetCurrent(bool automatic) =>
        StartCore(automatic) ?? GetStatus();

    private ToolUpdateStatus? StartCore(bool automatic)
    {
        lock (_gate)
        {
            if (_status.State == ToolUpdateState.Running)
            {
                return null;
            }

            _runCulture = automatic ? ServerCulture.English : ServerCulture.Current;
            _status = new ToolUpdateStatus(
                ToolUpdateState.Running,
                Succeeded: null,
                YtDlp: null,
                SpotDl: null,
                ErrorMessage: null,
                StartedAtUtc: DateTimeOffset.UtcNow,
                CompletedAtUtc: null,
                Automatic: automatic,
                NextAutomaticRunAtUtc: _status.NextAutomaticRunAtUtc);

            _triggerChannel.Writer.TryWrite(0);
            return _status;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var _ in _triggerChannel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            CultureInfo culture;
            lock (_gate)
            {
                culture = _runCulture;
            }

            using var language = ServerCulture.Use(culture);
            try
            {
                using var tools = await WaitForToolsAsync(stoppingToken).ConfigureAwait(false);
                // Only the server shutdown token (stoppingToken) is used, never the HTTP request's CancellationToken.
                var report = await _runner.UpdateToolsAsync(stoppingToken).ConfigureAwait(false);
                var errorMessage = report.Succeeded ? null : FormatCombinedErrors(report);

                Complete(ToolUpdateState.Completed, report.Succeeded, report.YtDlp, report.SpotDl, errorMessage);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                Complete(
                    ToolUpdateState.Completed,
                    succeeded: false,
                    ytDlp: null,
                    spotDl: null,
                    errorMessage: ServerMessages.ToolUpdateInterrupted);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error while updating the tools in the background.");
                Complete(ToolUpdateState.Completed, succeeded: false, ytDlp: null, spotDl: null, errorMessage: ex.Message);
            }
        }
    }

    /// <summary>Waits for the running download, and says so in the status.</summary>
    private async Task<IDisposable> WaitForToolsAsync(CancellationToken stoppingToken)
    {
        var entering = _toolUse.EnterAsync(stoppingToken);
        if (!entering.IsCompleted)
        {
            _logger.LogInformation("The tools update waits for the running download.");
            SetWaiting(true);
        }

        var tools = await entering.ConfigureAwait(false);
        SetWaiting(null);
        return tools;
    }

    private void SetWaiting(bool? waiting)
    {
        lock (_gate)
        {
            _status = _status with { WaitingForDownload = waiting };
        }
    }

    private void Complete(
        ToolUpdateState state,
        bool? succeeded,
        ToolCommandResult? ytDlp,
        ToolCommandResult? spotDl,
        string? errorMessage)
    {
        ToolUpdateStatus completed;
        lock (_gate)
        {
            completed = _status with
            {
                State = state,
                Succeeded = succeeded,
                YtDlp = ytDlp,
                SpotDl = spotDl,
                ErrorMessage = errorMessage,
                WaitingForDownload = null,
                CompletedAtUtc = DateTimeOffset.UtcNow
            };
            _status = completed;
        }

        // The result of every run (also an automatic one) must stay in the server log.
        var trigger = completed.Automatic == true ? "automatic" : "manual";
        if (completed.Succeeded == true)
        {
            _logger.LogInformation("Tools update ({Trigger}) succeeded.", trigger);
        }
        else
        {
            _logger.LogWarning(
                "Tools update ({Trigger}) failed: {Error}",
                trigger,
                completed.ErrorMessage ?? "unknown error");
        }
    }

    private static string? FormatCombinedErrors(ToolUpdateReport report)
    {
        var errors = new List<string>();
        if (!report.YtDlp.Succeeded)
        {
            errors.Add($"yt-dlp: {DescribeToolError(report.YtDlp)}");
        }

        if (!report.SpotDl.Succeeded)
        {
            errors.Add($"spotDL: {DescribeToolError(report.SpotDl)}");
        }

        return errors.Count > 0 ? string.Join("; ", errors) : null;
    }

    private static string DescribeToolError(ToolCommandResult result) =>
        string.IsNullOrWhiteSpace(result.ErrorMessage)
            ? ServerCulture.Format(ServerMessages.ExitCode, result.ExitCode)
            : result.ErrorMessage.Trim();
}
