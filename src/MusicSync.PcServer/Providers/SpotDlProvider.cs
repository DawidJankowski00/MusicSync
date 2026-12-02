using System.ComponentModel;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MusicSync.Shared;

namespace MusicSync.PcServer.Providers;

/// <summary>
/// Konfiguracja procesu CLI <c>spotdl</c> dla <see cref="SpotDlProvider"/>.
/// </summary>
public sealed class SpotDlProviderOptions
{
    public string ExecutablePath { get; set; } = "spotdl";

    public IReadOnlyList<string> PrefixArguments { get; set; } = [];

    public string OutputTemplate { get; set; } = "{artist} - {title}.{output-ext}";

    public string? FfmpegPath { get; set; }
}

/// <summary>
/// Silnik 1 (<see cref="DownloadEngine.SpotDl"/>): uruchamia <c>spotdl download</c> z szablonem nazwy i formatem,
/// raportuje postęp z wyjścia procesu oraz zlicza gotowe pliki audio w katalogu zadania.
/// </summary>
public sealed partial class SpotDlProvider : IDownloadProvider
{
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

    [GeneratedRegex(@"Found\s+(\d+)\s+songs?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FoundSongsRegex();

    private readonly SpotDlProviderOptions _options;
    private readonly IStreamingProcessRunner _processRunner;
    private readonly ILogger<SpotDlProvider> _logger;

    public SpotDlProvider(
        SpotDlProviderOptions? options = null,
        IStreamingProcessRunner? processRunner = null,
        ILogger<SpotDlProvider>? logger = null)
    {
        _options = options ?? new SpotDlProviderOptions();
        _processRunner = processRunner ?? new ProcessRunner();
        _logger = logger ?? NullLogger<SpotDlProvider>.Instance;
    }

    public DownloadEngine Engine => DownloadEngine.SpotDl;

    public IReadOnlyList<string> BuildArguments(string url, string outputDirectory, string audioFormat)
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

        if (string.IsNullOrWhiteSpace(outputDirectory) || outputDirectory.Contains('\0'))
        {
            throw new ArgumentException("Output directory is invalid.", nameof(outputDirectory));
        }

        if (string.IsNullOrWhiteSpace(audioFormat) || !AudioFormatRegex().IsMatch(audioFormat.Trim()))
        {
            throw new ArgumentException($"Invalid audio format '{audioFormat}'.", nameof(audioFormat));
        }

        var args = new List<string>(_options.PrefixArguments.Count + 8);
        args.AddRange(_options.PrefixArguments);
        args.Add("download");
        args.Add(trimmedUrl);
        args.Add("--output");
        args.Add(Path.Combine(outputDirectory, _options.OutputTemplate));
        args.Add("--format");
        args.Add(audioFormat.Trim().ToLowerInvariant());

        if (!string.IsNullOrWhiteSpace(_options.FfmpegPath))
        {
            args.Add("--ffmpeg");
            args.Add(_options.FfmpegPath.Trim());
        }

        return args;
    }

    public async Task<DownloadResult> DownloadAsync(
        string url,
        string outputDirectory,
        string audioFormat,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var arguments = BuildArguments(url, outputDirectory, audioFormat);
        Directory.CreateDirectory(outputDirectory);

        var progressGate = new Lock();
        var discoveredTotal = 0;
        string? lastLine = null;

        ProcessRunResult runResult;
        try
        {
            runResult = await _processRunner.RunAsync(
                _options.ExecutablePath,
                arguments,
                outputDirectory,
                line =>
                {
                    int snapshotTotal;
                    int readyNow;

                    lock (progressGate)
                    {
                        lastLine = line;
                        var match = FoundSongsRegex().Match(line);
                        if (match.Success && int.TryParse(match.Groups[1].Value, out var parsedTotal) && parsedTotal > 0)
                        {
                            discoveredTotal = parsedTotal;
                        }

                        readyNow = CountReadyAudioFiles(outputDirectory);
                        snapshotTotal = Math.Max(discoveredTotal, readyNow);
                    }

                    progress?.Report(new DownloadProgress(snapshotTotal, readyNow, line));
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
        {
            _logger.LogWarning(ex, "Nie udało się uruchomić procesu spotDL ({Executable}).", _options.ExecutablePath);
            return new DownloadResult(
                DownloadOutcome.Failed,
                0,
                $"Nie znaleziono programu '{_options.ExecutablePath}'. Zainstaluj Python 3.10+ oraz uruchom: pip install spotdl");
        }

        var readyFiles = CountReadyAudioFiles(outputDirectory);
        var totalFiles = Math.Max(discoveredTotal, readyFiles);
        var lastMessage = lastLine
                          ?? runResult.LastErrorLine
                          ?? runResult.LastOutputLine
                          ?? (runResult.ExitCode == 0
                              ? "Pobieranie zakończone."
                              : $"Proces spotDL zakończył się kodem {runResult.ExitCode}.");

        var outcome = DetermineOutcome(runResult.ExitCode, discoveredTotal, readyFiles);
        return new DownloadResult(outcome, totalFiles, lastMessage);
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
