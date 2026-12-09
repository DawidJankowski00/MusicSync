using System.ComponentModel;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MusicSync.Shared;

namespace MusicSync.PcServer.Providers;

/// <summary>
/// Rozszerzenie <see cref="IDownloadProvider"/> dla silników potrafiących pobrać tylko wybrane utwory z playlisty.
/// </summary>
public interface ITrackSelectionDownloadProvider : IDownloadProvider
{
    /// <summary>
    /// Pobiera wyłącznie wskazane <paramref name="trackIds"/>. Parametr <paramref name="playlistUrl"/>
    /// jest walidowany jako adres <c>http(s)://</c> dla kontekstu zadania, natomiast silnik pobiera
    /// pojedyncze adresy <c>https://open.spotify.com/track/{id}</c> bez weryfikacji przynależności
    /// utworów do playlisty po stronie serwera.
    /// </summary>
    Task<DownloadResult> DownloadTracksAsync(
        string playlistUrl,
        IReadOnlyList<string> trackIds,
        string outputDirectory,
        string audioFormat,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Konfiguracja procesu CLI <c>spotdl</c> dla <see cref="SpotDlProvider"/>.
/// </summary>
public sealed class SpotDlProviderOptions
{
    public const string SectionName = "SpotDl";

    public string ExecutablePath { get; set; } = SpotDlToolPathResolver.DefaultExecutablePath;

    public IReadOnlyList<string> PrefixArguments { get; set; } = [];

    public string OutputTemplate { get; set; } = "{artist} - {title}.{output-ext}";

    public string? FfmpegPath { get; set; }
}

/// <summary>
/// Silnik 1 (<see cref="DownloadEngine.SpotDl"/>): uruchamia <c>spotdl download</c> z szablonem nazwy, formatem
/// oraz zapisem metadanych <c>--save-file</c> (do odczytu <c>trackId</c>), raportuje postęp i zlicza gotowe pliki.
/// </summary>
public sealed partial class SpotDlProvider : ITrackSelectionDownloadProvider
{
    public const string MetadataFileName = "job.spotdl";

    private static readonly HashSet<string> AllowedAudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3",
        ".m4a",
        ".flac",
        ".opus",
        ".ogg",
        ".wav",
        ".aac"
    };

    [GeneratedRegex(@"^[a-zA-Z0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex AudioFormatRegex();

    [GeneratedRegex(@"^[A-Za-z0-9]{22}$", RegexOptions.CultureInvariant)]
    private static partial Regex SpotifyTrackIdRegex();

    [GeneratedRegex(@"Found\s+(\d+)\s+songs?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FoundSongsRegex();

    [GeneratedRegex(@"^\s*Saved\s+\d+\s+songs?\s+to\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SavedSongsToRegex();

    private readonly SpotDlProviderOptions _options;
    private readonly IStreamingProcessRunner _processRunner;
    private readonly ILogger<SpotDlProvider> _logger;
    private readonly SpotDlToolPathResolver? _toolPathResolver;

    public SpotDlProvider(
        SpotDlProviderOptions? options = null,
        IStreamingProcessRunner? processRunner = null,
        ILogger<SpotDlProvider>? logger = null,
        SpotDlToolPathResolver? toolPathResolver = null)
    {
        _options = options ?? new SpotDlProviderOptions();
        _processRunner = processRunner ?? new ProcessRunner();
        _logger = logger ?? NullLogger<SpotDlProvider>.Instance;
        _toolPathResolver = toolPathResolver;
    }

    public DownloadEngine Engine => DownloadEngine.SpotDl;

    public IReadOnlyList<string> BuildArguments(string url, string outputDirectory, string audioFormat) =>
        BuildArguments([url], outputDirectory, audioFormat);

    public IReadOnlyList<string> BuildArguments(
        IReadOnlyList<string> inputs,
        string outputDirectory,
        string audioFormat,
        string? saveFilePath = null) =>
        BuildArguments(inputs, outputDirectory, audioFormat, ResolveToolPaths(), saveFilePath);

    private IReadOnlyList<string> BuildArguments(
        IReadOnlyList<string> inputs,
        string outputDirectory,
        string audioFormat,
        SpotDlToolPaths toolPaths,
        string? saveFilePath)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count == 0)
        {
            throw new ArgumentException("At least one input URL is required.", nameof(inputs));
        }

        if (string.IsNullOrWhiteSpace(outputDirectory) || outputDirectory.Contains('\0'))
        {
            throw new ArgumentException("Output directory is invalid.", nameof(outputDirectory));
        }

        if (string.IsNullOrWhiteSpace(audioFormat) || !AudioFormatRegex().IsMatch(audioFormat.Trim()))
        {
            throw new ArgumentException($"Invalid audio format '{audioFormat}'.", nameof(audioFormat));
        }

        if (saveFilePath is not null && (string.IsNullOrWhiteSpace(saveFilePath) || saveFilePath.Contains('\0')))
        {
            throw new ArgumentException("Save file path is invalid.", nameof(saveFilePath));
        }

        var validatedInputs = new List<string>(inputs.Count);
        foreach (var rawUrl in inputs)
        {
            validatedInputs.Add(ValidateDownloadUrl(rawUrl));
        }

        var args = new List<string>(_options.PrefixArguments.Count + validatedInputs.Count + 10);
        args.AddRange(_options.PrefixArguments);
        args.Add("download");
        args.AddRange(validatedInputs);
        args.Add("--output");
        args.Add(Path.Combine(outputDirectory, _options.OutputTemplate));
        args.Add("--format");
        args.Add(audioFormat.Trim().ToLowerInvariant());

        if (!string.IsNullOrWhiteSpace(saveFilePath))
        {
            args.Add("--save-file");
            args.Add(saveFilePath);
        }

        if (!string.IsNullOrWhiteSpace(toolPaths.FfmpegPath))
        {
            args.Add("--ffmpeg");
            args.Add(toolPaths.FfmpegPath.Trim());
        }

        return args;
    }

    public IReadOnlyList<string> BuildTrackDownloadArguments(
        IReadOnlyList<string> trackIds,
        string outputDirectory,
        string audioFormat,
        string? saveFilePath = null)
    {
        var trackUrls = BuildTrackUrls(trackIds);
        return BuildArguments(trackUrls, outputDirectory, audioFormat, saveFilePath);
    }

    public Task<DownloadResult> DownloadAsync(
        string url,
        string outputDirectory,
        string audioFormat,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var toolPaths = ResolveToolPaths();
        var saveFilePath = Path.Combine(outputDirectory, MetadataFileName);
        var arguments = BuildArguments([url], outputDirectory, audioFormat, toolPaths, saveFilePath);
        return RunDownloadAsync(
            arguments,
            outputDirectory,
            toolPaths.ExecutablePath,
            initialExpectedTotal: 0,
            progress,
            cancellationToken);
    }

    public Task<DownloadResult> DownloadTracksAsync(
        string playlistUrl,
        IReadOnlyList<string> trackIds,
        string outputDirectory,
        string audioFormat,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _ = ValidateDownloadUrl(playlistUrl);
        var toolPaths = ResolveToolPaths();
        var trackUrls = BuildTrackUrls(trackIds);
        var saveFilePath = Path.Combine(outputDirectory, MetadataFileName);
        var arguments = BuildArguments(trackUrls, outputDirectory, audioFormat, toolPaths, saveFilePath);
        return RunDownloadAsync(
            arguments,
            outputDirectory,
            toolPaths.ExecutablePath,
            initialExpectedTotal: trackUrls.Count,
            progress,
            cancellationToken);
    }

    private async Task<DownloadResult> RunDownloadAsync(
        IReadOnlyList<string> arguments,
        string outputDirectory,
        string executablePath,
        int initialExpectedTotal,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(outputDirectory);

        var progressGate = new Lock();
        var discoveredTotal = initialExpectedTotal;
        var ignoringSaveFileOutput = false;
        string? lastLine = null;
        // stdout i stderr są czytane równolegle, więc kolejność linii z dwóch strumieni nie jest pewna.
        // Przy błędzie procesu pokazujemy ostatnią linię błędu, a nie tę, która akurat przyszła później.
        string? lastErrorLine = null;

        ProcessRunResult runResult;
        try
        {
            runResult = await _processRunner.RunAsync(
                executablePath,
                arguments,
                outputDirectory,
                line =>
                {
                    int snapshotTotal;
                    int readyNow;
                    bool ignoreLine;

                    lock (progressGate)
                    {
                        ignoreLine = false;
                        if (SavedSongsToRegex().IsMatch(line) ||
                            ((ignoringSaveFileOutput || line.TrimEnd().EndsWith(".spotdl", StringComparison.OrdinalIgnoreCase)) &&
                             line.Contains(MetadataFileName, StringComparison.OrdinalIgnoreCase)))
                        {
                            ignoringSaveFileOutput = true;
                            ignoreLine = true;
                        }
                        else if (ignoringSaveFileOutput)
                        {
                            if (IsErrorOrStatusLine(line))
                            {
                                ignoringSaveFileOutput = false;
                            }
                            else
                            {
                                ignoreLine = true;
                            }
                        }

                        if (!ignoreLine)
                        {
                            lastLine = line;
                            if (IsErrorLine(line))
                            {
                                lastErrorLine = line;
                            }
                        }

                        var match = FoundSongsRegex().Match(line);
                        if (match.Success && int.TryParse(match.Groups[1].Value, out var parsedTotal) && parsedTotal > 0)
                        {
                            discoveredTotal = parsedTotal;
                        }

                        readyNow = CountReadyAudioFiles(outputDirectory);
                        snapshotTotal = Math.Max(discoveredTotal, readyNow);
                    }

                    if (!ignoreLine)
                    {
                        progress?.Report(new DownloadProgress(snapshotTotal, readyNow, line));
                    }
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
        {
            _logger.LogWarning(ex, "Nie udało się uruchomić procesu spotDL ({Executable}).", executablePath);
            return new DownloadResult(
                DownloadOutcome.Failed,
                0,
                $"Nie znaleziono programu '{executablePath}'. Jeśli serwer właśnie pobiera spotDL w tle, " +
                "spróbuj ponownie za chwilę. Możesz też zainstalować Python 3.10+ i uruchomić: pip install spotdl.");
        }

        var readyFiles = CountReadyAudioFiles(outputDirectory);
        var totalFiles = Math.Max(discoveredTotal, readyFiles);
        var lastMessage = (runResult.ExitCode != 0 ? lastErrorLine : null)
                          ?? lastLine
                          ?? (runResult.ExitCode == 0
                              ? "Pobieranie zakończone."
                              : runResult.LastErrorLine
                                ?? runResult.LastOutputLine
                                ?? $"Proces spotDL zakończył się kodem {runResult.ExitCode}.");

        var outcome = DetermineOutcome(runResult.ExitCode, discoveredTotal, readyFiles);
        return new DownloadResult(outcome, totalFiles, lastMessage);
    }

    private SpotDlToolPaths ResolveToolPaths() =>
        _toolPathResolver?.Resolve() ?? new SpotDlToolPaths(_options.ExecutablePath, _options.FfmpegPath);

    private static bool IsErrorLine(string line) =>
        line.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Exception", StringComparison.OrdinalIgnoreCase);

    private static bool IsErrorOrStatusLine(string line) =>
        line.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Exception", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Downloaded", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Skipping", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Found", StringComparison.OrdinalIgnoreCase);

    private static string ValidateDownloadUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException("URL cannot be null or whitespace.", nameof(url));
        }

        var trimmedUrl = url.Trim();
        if (trimmedUrl.Contains('\r') || trimmedUrl.Contains('\n') || trimmedUrl.Contains('\0'))
        {
            throw new ArgumentException("URL contains forbidden control characters.", nameof(url));
        }

        if (!Uri.TryCreate(trimmedUrl, UriKind.Absolute, out var parsedUri) ||
            (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"Unsupported download URL '{url}'. Expected http:// or https://.", nameof(url));
        }

        return trimmedUrl;
    }

    private static List<string> BuildTrackUrls(IReadOnlyList<string> trackIds)
    {
        ArgumentNullException.ThrowIfNull(trackIds);
        if (trackIds.Count == 0)
        {
            throw new ArgumentException("At least one Spotify track ID is required.", nameof(trackIds));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var trackUrls = new List<string>(trackIds.Count);
        foreach (var rawId in trackIds)
        {
            if (string.IsNullOrWhiteSpace(rawId))
            {
                throw new ArgumentException("Track ID cannot be empty.", nameof(trackIds));
            }

            var trimmed = rawId.Trim();
            if (!SpotifyTrackIdRegex().IsMatch(trimmed))
            {
                throw new ArgumentException($"Invalid Spotify track ID '{rawId}'.", nameof(trackIds));
            }

            if (seen.Add(trimmed))
            {
                trackUrls.Add($"https://open.spotify.com/track/{trimmed}");
            }
        }

        return trackUrls;
    }

    private static DownloadOutcome DetermineOutcome(int exitCode, int discoveredTotal, int readyFiles)
    {
        if (exitCode == 0)
        {
            if (readyFiles == 0)
            {
                return DownloadOutcome.Failed;
            }

            if (discoveredTotal > 0 && readyFiles < discoveredTotal)
            {
                return DownloadOutcome.PartiallyCompleted;
            }

            return DownloadOutcome.Completed;
        }

        return readyFiles > 0 ? DownloadOutcome.PartiallyCompleted : DownloadOutcome.Failed;
    }

    private static int CountReadyAudioFiles(string outputDirectory)
    {
        if (!Directory.Exists(outputDirectory))
        {
            return 0;
        }

        return Directory.EnumerateFiles(outputDirectory, "*", SearchOption.TopDirectoryOnly)
            .Count(path => AllowedAudioExtensions.Contains(Path.GetExtension(path)));
    }
}
