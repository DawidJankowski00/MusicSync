namespace MusicSync.PcServer.Providers;

/// <summary>Ścieżki spotDL i FFmpeg używane przez jedno uruchomienie.</summary>
public sealed record SpotDlToolPaths(string ExecutablePath, string? FfmpegPath);

/// <summary>
/// Ustala ścieżki spotDL i FFmpeg na początku każdego zadania. Dzięki temu narzędzia pobrane
/// w tle po starcie serwera są widoczne bez restartu. Jawna ścieżka z sekcji <c>SpotDl</c>
/// ma pierwszeństwo przed plikami w <c>tools/</c>.
/// </summary>
public sealed class SpotDlToolPathResolver
{
    public const string DefaultExecutablePath = "spotdl";

    // Te same lokalizacje, w których ToolBootstrapper wykrywa narzędzia (GET /api/health).
    private static readonly string[] SpotDlLocalCandidates = ["spotdl.exe", "spotdl"];

    private static readonly string[] FfmpegLocalCandidates =
    [
        "ffmpeg.exe",
        Path.Combine("ffmpeg", "bin", "ffmpeg.exe"),
        Path.Combine("ffmpeg", "ffmpeg.exe"),
        "ffmpeg",
        Path.Combine("ffmpeg", "bin", "ffmpeg")
    ];

    private readonly SpotDlProviderOptions _options;
    private readonly string _toolsDirectory;
    private readonly bool _executablePathIsExplicit;

    public SpotDlToolPathResolver(
        SpotDlProviderOptions options,
        string toolsDirectory,
        bool executablePathIsExplicit = false)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _toolsDirectory = toolsDirectory ?? throw new ArgumentNullException(nameof(toolsDirectory));
        _executablePathIsExplicit = executablePathIsExplicit;
    }

    public SpotDlToolPaths Resolve()
    {
        return new SpotDlToolPaths(ResolveExecutablePath(), ResolveFfmpegPath());
    }

    private string ResolveExecutablePath()
    {
        if (IsExecutablePathExplicit && !string.IsNullOrWhiteSpace(_options.ExecutablePath))
        {
            return _options.ExecutablePath;
        }

        return FirstExisting(_toolsDirectory, SpotDlLocalCandidates)
               ?? (string.IsNullOrWhiteSpace(_options.ExecutablePath)
                   ? DefaultExecutablePath
                   : _options.ExecutablePath);
    }

    private string? ResolveFfmpegPath()
    {
        if (!string.IsNullOrWhiteSpace(_options.FfmpegPath))
        {
            return _options.FfmpegPath;
        }

        return FirstExisting(_toolsDirectory, FfmpegLocalCandidates);
    }

    private bool IsExecutablePathExplicit =>
        _executablePathIsExplicit ||
        (!string.IsNullOrWhiteSpace(_options.ExecutablePath) &&
         !string.Equals(_options.ExecutablePath.Trim(), DefaultExecutablePath, StringComparison.Ordinal));

    private static string? FirstExisting(string directory, params string[] relativePaths) =>
        relativePaths.Select(relative => Path.Combine(directory, relative)).FirstOrDefault(File.Exists);
}
