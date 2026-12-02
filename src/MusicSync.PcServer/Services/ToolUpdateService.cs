using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MusicSync.Shared;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Stan zadania aktualizacji narzędzi CLI (<c>yt-dlp</c> i <c>spotdl</c>) wykonywanego w tle.
/// </summary>
[JsonConverter(typeof(CamelCaseEnumConverter<ToolUpdateState>))]
public enum ToolUpdateState
{
    Idle,
    Running,
    Completed
}

/// <summary>
/// Migawka bieżącego lub ostatniego uruchomienia aktualizacji narzędzi w tle.
/// </summary>
public sealed record ToolUpdateStatus(
    ToolUpdateState State,
    bool? Succeeded,
    ToolCommandResult? YtDlp,
    ToolCommandResult? SpotDl,
    string? ErrorMessage,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? CompletedAtUtc)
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
/// Wykonuje aktualizację narzędzi (<c>yt-dlp -U</c> oraz <c>pip install -U spotdl</c>) w tle
/// poprzez <see cref="Channel{T}"/>, niezależnie od cyklu życia żądania HTTP i rozłączeń klienta.
/// </summary>
public sealed class ToolUpdateService : BackgroundService
{
    private readonly ToolBootstrapper _bootstrapper;
    private readonly ILogger<ToolUpdateService> _logger;
    private readonly Lock _gate = new();
    private readonly Channel<byte> _triggerChannel = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.DropWrite
    });

    private ToolUpdateStatus _status = ToolUpdateStatus.Idle;

    public ToolUpdateService(
        ToolBootstrapper bootstrapper,
        ILogger<ToolUpdateService>? logger = null)
    {
        _bootstrapper = bootstrapper ?? throw new ArgumentNullException(nameof(bootstrapper));
        _logger = logger ?? NullLogger<ToolUpdateService>.Instance;
    }

    public ToolUpdateStatus GetStatus()
    {
        lock (_gate)
        {
            return _status;
        }
    }

    public ToolUpdateStatus StartOrGetCurrent()
    {
        lock (_gate)
        {
            if (_status.State == ToolUpdateState.Running)
            {
                return _status;
            }

            _status = new ToolUpdateStatus(
                ToolUpdateState.Running,
                Succeeded: null,
                YtDlp: null,
                SpotDl: null,
                ErrorMessage: null,
                StartedAtUtc: DateTimeOffset.UtcNow,
                CompletedAtUtc: null);

            _triggerChannel.Writer.TryWrite(0);
            return _status;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var _ in _triggerChannel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                // Używamy wyłącznie tokena zamykania serwera (stoppingToken), nigdy CancellationToken żądania HTTP.
                var report = await _bootstrapper.UpdateToolsAsync(stoppingToken).ConfigureAwait(false);
                var errorMessage = report.Succeeded ? null : FormatCombinedErrors(report);

                lock (_gate)
                {
                    _status = new ToolUpdateStatus(
                        ToolUpdateState.Completed,
                        report.Succeeded,
                        report.YtDlp,
                        report.SpotDl,
                        errorMessage,
                        _status.StartedAtUtc,
                        DateTimeOffset.UtcNow);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                lock (_gate)
                {
                    _status = new ToolUpdateStatus(
                        ToolUpdateState.Completed,
                        Succeeded: false,
                        YtDlp: null,
                        SpotDl: null,
                        ErrorMessage: "Aktualizacja narzędzi została przerwana podczas zamykania serwera.",
                        StartedAtUtc: _status.StartedAtUtc,
                        CompletedAtUtc: DateTimeOffset.UtcNow);
                }

                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Nieoczekiwany błąd podczas aktualizacji narzędzi w tle.");
                lock (_gate)
                {
                    _status = new ToolUpdateStatus(
                        ToolUpdateState.Completed,
                        Succeeded: false,
                        YtDlp: null,
                        SpotDl: null,
                        ErrorMessage: ex.Message,
                        StartedAtUtc: _status.StartedAtUtc,
                        CompletedAtUtc: DateTimeOffset.UtcNow);
                }
            }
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
            ? $"kod wyjścia {result.ExitCode}"
            : result.ErrorMessage.Trim();
}
