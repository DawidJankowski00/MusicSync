using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

namespace MusicSync.PcServer.Providers;

/// <summary>
/// Konfiguracja silnika 2 (<see cref="DownloadEngine.SpotifyDirect"/>) ładowana z sekcji <c>SpotifyDirect</c>
/// w lokalnym pliku <c>appsettings.Local.json</c>.
/// Domyślne flagi odpowiadają Zotify (<c>https://github.com/zotify-dev/zotify</c>,
/// aktywny fork <c>https://github.com/Googolplexed0/zotify</c>, licencja Zlib), opartemu na librespot.
/// </summary>
public sealed class SpotifyDirectOptions
{
    public const string SectionName = "SpotifyDirect";

    public string ExecutablePath { get; set; } = string.Empty;

    public string[] Arguments { get; set; } =
    [
        "--credentials-location",
        "{credentialsPath}",
        "--root-path",
        "{outputDirectory}",
        "--output",
        "{artist} - {song_name}.{ext}",
        "--download-format",
        "{audioFormat}",
        "--bulk-wait-time",
        "{bulkWaitSeconds}",
        "{url}"
    ];

    public string CredentialsPath { get; set; } = string.Empty;

    public double MinDelaySeconds { get; set; } = 3.0;

    public double MaxDelaySeconds { get; set; } = 8.0;

    public bool SearchPath { get; set; } = true;

    /// <summary>
    /// Opcjonalna lista katalogów zamiast zmiennej środowiskowej PATH (używana w testach do pełnej izolacji).
    /// </summary>
    public IReadOnlyList<string>? PathDirectories { get; set; }
}

/// <summary>
/// Weryfikuje, czy skonfigurowane narzędzie CLI (np. Zotify) oraz niepusty plik sesji istnieją na dysku.
/// </summary>
public sealed class SpotifyDirectAvailability
{
    private static readonly string[] DefaultWindowsPathExtensions = [".exe", ".cmd", ".bat", ".com"];

    private readonly SpotifyDirectOptions _options;

    public SpotifyDirectAvailability(IOptions<SpotifyDirectOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
    }

    public SpotifyDirectAvailability(SpotifyDirectOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public bool IsAvailable() => TryResolveExecutable(out _) && HasValidCredentials();

    public bool TryResolveExecutable(out string resolvedPath)
    {
        resolvedPath = string.Empty;
        var configured = _options.ExecutablePath;
        if (string.IsNullOrWhiteSpace(configured) || configured.Contains('\0'))
        {
            return false;
        }

        var trimmed = configured.Trim();
        var hasDirectoryPart = Path.IsPathRooted(trimmed)
                               || trimmed.Contains(Path.DirectorySeparatorChar)
                               || trimmed.Contains(Path.AltDirectorySeparatorChar);

        if (hasDirectoryPart)
        {
            if (File.Exists(trimmed))
            {
                resolvedPath = trimmed;
                return true;
            }

            return false;
        }

        if (!_options.SearchPath)
        {
            return false;
        }

        foreach (var directory in GetSearchDirectories())
        {
            if (TryFindInDirectory(directory, trimmed, out resolvedPath))
            {
                return true;
            }
        }

        return false;
    }

    public bool HasValidCredentials()
    {
        var credentialsPath = _options.CredentialsPath;
        if (string.IsNullOrWhiteSpace(credentialsPath) || credentialsPath.Contains('\0'))
        {
            return false;
        }

        var trimmed = credentialsPath.Trim();
        if (!File.Exists(trimmed))
        {
            return false;
        }

        try
        {
            var info = new FileInfo(trimmed);
            if (info.Length <= 0)
            {
                return false;
            }

            using var reader = new StreamReader(trimmed);
            int ch;
            while ((ch = reader.Read()) != -1)
            {
                if (!char.IsWhiteSpace((char)ch))
                {
                    return true;
                }
            }

            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private IEnumerable<string> GetSearchDirectories()
    {
        if (_options.PathDirectories is not null)
        {
            return _options.PathDirectories.Where(dir => !string.IsNullOrWhiteSpace(dir));
        }

        var rawPath = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return [];
        }

        return rawPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static bool TryFindInDirectory(string directory, string commandName, out string resolvedPath)
    {
        var directCandidate = Path.Combine(directory, commandName);
        if (File.Exists(directCandidate))
        {
            resolvedPath = directCandidate;
            return true;
        }

        if (OperatingSystem.IsWindows() && string.IsNullOrEmpty(Path.GetExtension(commandName)))
        {
            foreach (var extension in GetWindowsPathExtensions())
            {
                var withExt = Path.Combine(directory, commandName + extension);
                if (File.Exists(withExt))
                {
                    resolvedPath = withExt;
                    return true;
                }
            }
        }

        resolvedPath = string.Empty;
        return false;
    }

    private static IReadOnlyList<string> GetWindowsPathExtensions()
    {
        var raw = Environment.GetEnvironmentVariable("PATHEXT");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DefaultWindowsPathExtensions;
        }

        var parts = raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ext => ext.ToLowerInvariant())
            .ToArray();
        return parts.Length > 0 ? parts : DefaultWindowsPathExtensions;
    }
}

/// <summary>
/// Silnik 2 (<see cref="DownloadEngine.SpotifyDirect"/>): uruchamia skonfigurowane narzędzie CLI oparte na librespot
/// (domyślnie Zotify) sekwencyjnie przez <see cref="RateLimiter"/> z losowym odstępem czasowym między utworami.
/// </summary>
public sealed partial class SpotifyDirectProvider : IDownloadProvider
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

    private readonly SpotifyDirectOptions _options;
    private readonly SpotifyDirectAvailability _availability;
    private readonly IToolProcessRunner _processRunner;
    private readonly RateLimiter _rateLimiter;
    private readonly ILogger<SpotifyDirectProvider> _logger;

    public SpotifyDirectProvider(
        SpotifyDirectOptions options,
        IToolProcessRunner processRunner,
        RateLimiter rateLimiter,
        ILogger<SpotifyDirectProvider>? logger = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _rateLimiter = rateLimiter ?? throw new ArgumentNullException(nameof(rateLimiter));
        _availability = new SpotifyDirectAvailability(_options);
        _logger = logger ?? NullLogger<SpotifyDirectProvider>.Instance;
    }

    public DownloadEngine Engine => DownloadEngine.SpotifyDirect;

    public IReadOnlyList<string> BuildArguments(string url, string outputDirectory, string audioFormat)
    {
        var trimmedUrl = ValidateUrl(url);

        if (string.IsNullOrWhiteSpace(outputDirectory) || outputDirectory.Contains('\0'))
        {
            throw new ArgumentException("Katalog wyjściowy jest nieprawidłowy.", nameof(outputDirectory));
        }

        if (string.IsNullOrWhiteSpace(audioFormat) || !AudioFormatRegex().IsMatch(audioFormat.Trim()))
        {
            throw new ArgumentException($"Nieprawidłowy format audio '{audioFormat}'.", nameof(audioFormat));
        }

        if (_options.Arguments is null || _options.Arguments.Length == 0)
        {
            throw new InvalidOperationException("Sekcja SpotifyDirect:Arguments nie może być pusta.");
        }

        var normalizedFormat = audioFormat.Trim().ToLowerInvariant();
        var credentialsPath = _options.CredentialsPath?.Trim() ?? string.Empty;
        var bulkWaitSeconds = ((int)Math.Ceiling(Math.Max(0, _options.MinDelaySeconds)))
            .ToString(CultureInfo.InvariantCulture);

        var result = new List<string>(_options.Arguments.Length);
        foreach (var template in _options.Arguments)
        {
            // Rozwijamy wyłącznie znane znaczniki MusicSync, zostawiając szablony Zotify (np. {artist}, {song_name}, {ext}).
            var expanded = template
                .Replace("{url}", trimmedUrl, StringComparison.Ordinal)
                .Replace("{outputDirectory}", outputDirectory, StringComparison.Ordinal)
                .Replace("{audioFormat}", normalizedFormat, StringComparison.Ordinal)
                .Replace("{credentialsPath}", credentialsPath, StringComparison.Ordinal)
                .Replace("{bulkWaitSeconds}", bulkWaitSeconds, StringComparison.Ordinal);

            result.Add(expanded);
        }

        return result;
    }

    public async Task<DownloadResult> DownloadAsync(
        string url,
        string outputDirectory,
        string audioFormat,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var arguments = BuildArguments(url, outputDirectory, audioFormat);

        if (!_availability.IsAvailable() || !_availability.TryResolveExecutable(out var resolvedExecutable))
        {
            return new DownloadResult(
                DownloadOutcome.Failed,
                0,
                "Silnik Spotify Direct nie jest skonfigurowany. Ustaw SpotifyDirect:ExecutablePath oraz SpotifyDirect:CredentialsPath w appsettings.Local.json.");
        }

        Directory.CreateDirectory(outputDirectory);

        var run = await _rateLimiter.ExecuteAsync(
                ct => RunSingleProcessAsync(resolvedExecutable, arguments, outputDirectory, ct),
                cancellationToken)
            .ConfigureAwait(false);

        var readyFiles = CountReadyAudioFiles(outputDirectory);
        progress?.Report(new DownloadProgress(readyFiles, readyFiles, run.Message));

        var outcome = DetermineSingleOutcome(run.Success, readyFiles);
        return new DownloadResult(outcome, readyFiles, run.Message);
    }

    public async Task<DownloadResult> DownloadBatchAsync(
        IReadOnlyList<string> trackUrls,
        string outputDirectory,
        string audioFormat,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trackUrls);
        if (trackUrls.Count == 0)
        {
            throw new ArgumentException("Lista utworów nie może być pusta.", nameof(trackUrls));
        }

        var plannedArguments = new List<IReadOnlyList<string>>(trackUrls.Count);
        foreach (var trackUrl in trackUrls)
        {
            plannedArguments.Add(BuildArguments(trackUrl, outputDirectory, audioFormat));
        }

        if (!_availability.IsAvailable() || !_availability.TryResolveExecutable(out var resolvedExecutable))
        {
            return new DownloadResult(
                DownloadOutcome.Failed,
                0,
                "Silnik Spotify Direct nie jest skonfigurowany. Ustaw SpotifyDirect:ExecutablePath oraz SpotifyDirect:CredentialsPath w appsettings.Local.json.");
        }

        Directory.CreateDirectory(outputDirectory);

        var succeededTracks = 0;
        var lastMessage = "Rozpoczęto pobieranie Spotify Direct.";

        foreach (var arguments in plannedArguments)
        {
            var run = await _rateLimiter.ExecuteAsync(
                    ct => RunSingleProcessAsync(resolvedExecutable, arguments, outputDirectory, ct),
                    cancellationToken)
                .ConfigureAwait(false);

            if (run.Success)
            {
                succeededTracks++;
            }

            lastMessage = run.Message;
            var readyFiles = CountReadyAudioFiles(outputDirectory);
            progress?.Report(new DownloadProgress(trackUrls.Count, readyFiles, lastMessage));
        }

        var totalReady = CountReadyAudioFiles(outputDirectory);
        var outcome = DetermineBatchOutcome(succeededTracks, trackUrls.Count, totalReady);
        return new DownloadResult(outcome, totalReady, lastMessage);
    }

    private async Task<SingleRunResult> RunSingleProcessAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        try
        {
            var output = await _processRunner.RunAsync(executablePath, arguments, outputDirectory, cancellationToken)
                .ConfigureAwait(false);

            var message = ExtractLastNonEmptyLine(output.StandardOutput)
                          ?? ExtractLastNonEmptyLine(output.StandardError)
                          ?? (output.ExitCode == 0
                              ? "Pobieranie Spotify Direct zakończone."
                              : $"Proces Spotify Direct zakończył się kodem {output.ExitCode}.");

            return new SingleRunResult(output.ExitCode == 0, message);
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
        {
            _logger.LogWarning(ex, "Nie udało się uruchomić narzędzia Spotify Direct ({Executable}).", executablePath);
            return new SingleRunResult(false, $"Nie znaleziono programu '{executablePath}'. Sprawdź konfigurację SpotifyDirect w appsettings.Local.json.");
        }
    }

    private static string ValidateUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException("Adres URL nie może być pusty.", nameof(url));
        }

        var trimmed = url.Trim();
        if (trimmed.Contains('\r') || trimmed.Contains('\n') || trimmed.Contains('\0'))
        {
            throw new ArgumentException("Adres URL zawiera niedozwolone znaki sterujące.", nameof(url));
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsedUri)
            || (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"Nieobsługiwany adres URL '{url}'. Oczekiwano http:// lub https://.", nameof(url));
        }

        return trimmed;
    }

    private static DownloadOutcome DetermineSingleOutcome(bool processSucceeded, int readyFiles)
    {
        if (processSucceeded && readyFiles > 0)
        {
            return DownloadOutcome.Completed;
        }

        return readyFiles > 0 ? DownloadOutcome.PartiallyCompleted : DownloadOutcome.Failed;
    }

    private static DownloadOutcome DetermineBatchOutcome(int succeededTracks, int totalTracks, int readyFiles)
    {
        if (succeededTracks == totalTracks && readyFiles > 0)
        {
            return DownloadOutcome.Completed;
        }

        return succeededTracks > 0 || readyFiles > 0
            ? DownloadOutcome.PartiallyCompleted
            : DownloadOutcome.Failed;
    }

    private static string? ExtractLastNonEmptyLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length > 0 ? lines[^1] : null;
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

    private sealed record SingleRunResult(bool Success, string Message);
}

/// <summary>
/// Rejestracja konfiguracji, dostępności, limitera tempa oraz <see cref="SpotifyDirectProvider"/> w kontenerze DI.
/// </summary>
public static class SpotifyDirectServiceCollectionExtensions
{
    public static IServiceCollection AddSpotifyDirect(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services
            .AddOptions<SpotifyDirectOptions>()
            .Bind(configuration.GetSection(SpotifyDirectOptions.SectionName))
            .Validate(
                o => o.MinDelaySeconds >= 0 && o.MaxDelaySeconds >= o.MinDelaySeconds,
                "SpotifyDirect:MaxDelaySeconds musi być większe lub równe SpotifyDirect:MinDelaySeconds oraz nieujemne.")
            .ValidateOnStart();

        services.AddSingleton<SpotifyDirectAvailability>();
        services.TryAddSingleton<IRateLimitClock, SystemRateLimitClock>();
        services.TryAddSingleton<IRateLimitRandom, SystemRateLimitRandom>();
        services.AddSingleton(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<SpotifyDirectOptions>>().Value;
            return new RateLimiter(
                new RateLimitOptions
                {
                    MinDelay = TimeSpan.FromSeconds(opts.MinDelaySeconds),
                    MaxDelay = TimeSpan.FromSeconds(opts.MaxDelaySeconds)
                },
                sp.GetRequiredService<IRateLimitClock>(),
                sp.GetRequiredService<IRateLimitRandom>());
        });

        services.AddSingleton(sp => new SpotifyDirectProvider(
            sp.GetRequiredService<IOptions<SpotifyDirectOptions>>().Value,
            sp.GetRequiredService<IToolProcessRunner>(),
            sp.GetRequiredService<RateLimiter>(),
            sp.GetService<ILogger<SpotifyDirectProvider>>()));

        services.AddKeyedSingleton<IDownloadProvider>(
            DownloadEngine.SpotifyDirect,
            (sp, _) => sp.GetRequiredService<SpotifyDirectProvider>());

        return services;
    }
}
