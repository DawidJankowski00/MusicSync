using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MusicSync.Shared;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Uruchamia jedną aktualizację narzędzi CLI. Wydzielone, żeby harmonogram i testy mogły
/// podstawić własną implementację zamiast prawdziwego <see cref="ToolBootstrapper"/>.
/// </summary>
public interface IToolUpdateRunner
{
    Task<ToolUpdateReport> UpdateToolsAsync(CancellationToken cancellationToken = default);
}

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
    DateTimeOffset? CompletedAtUtc,
    bool? Automatic = null,
    DateTimeOffset? NextAutomaticRunAtUtc = null)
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
    private readonly IToolUpdateRunner _runner;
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
        IToolUpdateRunner runner,
        ILogger<ToolUpdateService>? logger = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _logger = logger ?? NullLogger<ToolUpdateService>.Instance;
    }

    public ToolUpdateStatus GetStatus()
    {
        lock (_gate)
        {
            return _status;
        }
    }

    /// <summary>Zleca aktualizację z żądania HTTP albo zwraca trwającą (nigdy nie dubluje przebiegu).</summary>
    public ToolUpdateStatus StartOrGetCurrent() => StartOrGetCurrent(automatic: false);

    /// <summary>
    /// Zleca aktualizację z harmonogramu. Zwraca <c>false</c>, gdy aktualizacja już trwa
    /// (np. zlecona ręcznie) — wtedy harmonogram nie uruchamia drugiej.
    /// </summary>
    public bool TryStartAutomatic() => StartCore(automatic: true) is not null;

    /// <summary>Ustawia datę następnej automatycznej próby widoczną w statusie; <c>null</c> = wyłączona.</summary>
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
            try
            {
                // Używamy wyłącznie tokena zamykania serwera (stoppingToken), nigdy CancellationToken żądania HTTP.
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
                    errorMessage: "Aktualizacja narzędzi została przerwana podczas zamykania serwera.");
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Nieoczekiwany błąd podczas aktualizacji narzędzi w tle.");
                Complete(ToolUpdateState.Completed, succeeded: false, ytDlp: null, spotDl: null, errorMessage: ex.Message);
            }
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
                CompletedAtUtc = DateTimeOffset.UtcNow
            };
            _status = completed;
        }

        // Wynik każdego przebiegu (także automatycznego) musi zostać w logu serwera.
        var trigger = completed.Automatic == true ? "automatyczna" : "ręczna";
        if (completed.Succeeded == true)
        {
            _logger.LogInformation("Aktualizacja narzędzi ({Trigger}) zakończona sukcesem.", trigger);
        }
        else
        {
            _logger.LogWarning(
                "Aktualizacja narzędzi ({Trigger}) zakończona błędem: {Error}",
                trigger,
                completed.ErrorMessage ?? "nieznany błąd");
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
