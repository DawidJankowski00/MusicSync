using System.ComponentModel;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MusicSync.PcServer.Providers;
using MusicSync.Shared;

namespace MusicSync.PcServer.Services;

/// <summary>Ustawienia odczytu składu playlist (sekcja <c>PlaylistSnapshot</c>).</summary>
public sealed class PlaylistSnapshotOptions
{
    public const string SectionName = "PlaylistSnapshot";

    /// <summary>
    /// Limit czasu jednego odczytu. spotDL korzysta ze wspólnego dostępu do Spotify, który bywa dławiony:
    /// zmierzone 40 s dla 3 utworów i ~4 min dla 50, dlatego limit jest duży.
    /// </summary>
    public double ReadTimeoutMinutes { get; set; } = 15;

    /// <summary>Jak długo gotowy skład playlisty jest zwracany z pamięci bez ponownego odczytu.</summary>
    public double CacheMinutes { get; set; } = 10;

    /// <summary>Jak długo pamiętany jest błąd odczytu (żeby telefon nie uruchamiał spotDL w kółko).</summary>
    public double FailureCacheSeconds { get; set; } = 60;

    public TimeSpan ReadTimeout => TimeSpan.FromMinutes(ReadTimeoutMinutes);

    public TimeSpan CacheDuration => TimeSpan.FromMinutes(CacheMinutes);

    public TimeSpan FailureCacheDuration => TimeSpan.FromSeconds(FailureCacheSeconds);
}

/// <summary>Odczyt aktualnego składu playlisty bez pobierania audio.</summary>
public interface IPlaylistReader
{
    /// <param name="canonicalUrl">Adres z <see cref="PlaylistSnapshotParser.TryGetCanonicalPlaylistUrl"/>.</param>
    /// <exception cref="PlaylistReadException">Gdy spotDL nie odczytał playlisty.</exception>
    Task<PlaylistSnapshotResponse> ReadAsync(string canonicalUrl, CancellationToken cancellationToken = default);
}

/// <summary>
/// Uruchamia <c>spotdl save {url} --save-file {plik} --lyrics</c> w folderze tymczasowym i parsuje wynik.
/// Puste <c>--lyrics</c> wyłącza szukanie tekstów piosenek (Genius/AZLyrics/Musixmatch), które przy
/// <c>save</c> jest domyślne i tylko wydłuża odczyt.
/// </summary>
public sealed partial class PlaylistReader : IPlaylistReader
{
    private const int MaxRememberedLines = 200;

    private readonly SpotDlProviderOptions _spotDl;
    private readonly PlaylistSnapshotOptions _options;
    private readonly IStreamingProcessRunner _processRunner;
    private readonly ILogger<PlaylistReader> _logger;
    private readonly SpotDlToolPathResolver? _toolPathResolver;

    public PlaylistReader(
        SpotDlProviderOptions spotDl,
        PlaylistSnapshotOptions options,
        IStreamingProcessRunner processRunner,
        ILogger<PlaylistReader>? logger = null,
        SpotDlToolPathResolver? toolPathResolver = null)
    {
        _spotDl = spotDl ?? throw new ArgumentNullException(nameof(spotDl));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _logger = logger ?? NullLogger<PlaylistReader>.Instance;
        _toolPathResolver = toolPathResolver;
    }

    public IReadOnlyList<string> BuildArguments(string canonicalUrl, string saveFile) =>
        BuildArguments(canonicalUrl, saveFile, ResolveToolPaths());

    private IReadOnlyList<string> BuildArguments(string canonicalUrl, string saveFile, SpotDlToolPaths toolPaths)
    {
        var args = new List<string>(_spotDl.PrefixArguments.Count + 8);
        args.AddRange(_spotDl.PrefixArguments);
        args.Add("save");
        args.Add(canonicalUrl);
        args.Add("--save-file");
        args.Add(saveFile);
        if (!string.IsNullOrWhiteSpace(toolPaths.FfmpegPath))
        {
            args.Add("--ffmpeg");
            args.Add(toolPaths.FfmpegPath.Trim());
        }

        args.Add("--lyrics");
        return args;
    }

    public async Task<PlaylistSnapshotResponse> ReadAsync(string canonicalUrl, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalUrl);

        var toolPaths = ResolveToolPaths();
        var workDir = Path.Combine(Path.GetTempPath(), "musicsync-snapshot-" + Guid.NewGuid().ToString("N"));
        var saveFile = Path.Combine(workDir, "playlist.spotdl");
        Directory.CreateDirectory(workDir);

        var lines = new List<string>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.ReadTimeout);

        try
        {
            ProcessRunResult result;
            try
            {
                result = await _processRunner.RunAsync(
                    toolPaths.ExecutablePath,
                    BuildArguments(canonicalUrl, saveFile, toolPaths),
                    workDir,
                    line =>
                    {
                        lock (lines)
                        {
                            lines.Add(line);
                            if (lines.Count > MaxRememberedLines)
                            {
                                lines.RemoveAt(0);
                            }
                        }
                    },
                    timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new PlaylistReadException(
                    $"Odczyt playlisty przekroczył {_options.ReadTimeout.TotalMinutes:0} min (Spotify dławi zapytania). Spróbuj później.");
            }
            catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
            {
                _logger.LogWarning(ex, "Nie udało się uruchomić spotDL ({Executable}).", toolPaths.ExecutablePath);
                throw new PlaylistReadException(
                    $"Nie znaleziono programu '{toolPaths.ExecutablePath}'. Jeśli serwer właśnie pobiera spotDL w tle, " +
                    "spróbuj ponownie za chwilę. Możesz też zainstalować Python 3.10+ i uruchomić: pip install spotdl.", ex);
            }

            string[] output;
            lock (lines)
            {
                output = [.. lines];
            }

            if (result.ExitCode != 0 || !File.Exists(saveFile))
            {
                var reason = DescribeFailure(output, result.ExitCode);
                _logger.LogWarning("spotDL nie odczytał playlisty {Url}: {Reason}", canonicalUrl, reason);
                throw new PlaylistReadException(reason);
            }

            var json = await File.ReadAllTextAsync(saveFile, cancellationToken).ConfigureAwait(false);
            return PlaylistSnapshotParser.Parse(json, canonicalUrl);
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }
    }

    /// <summary>
    /// Czytelny powód błędu z wyjścia spotDL. Błąd Pythona ma postać „SpotifyException: treść”, a rich
    /// zawija go na kilka linii, więc bierzemy ostatnią taką linię razem z jej kontynuacją.
    /// </summary>
    public static string DescribeFailure(IReadOnlyList<string> outputLines, int exitCode)
    {
        var start = -1;
        for (var i = outputLines.Count - 1; i >= 0; i--)
        {
            if (ExceptionLineRegex().IsMatch(outputLines[i]))
            {
                start = i;
                break;
            }
        }

        string? detail = null;
        if (start >= 0)
        {
            detail = string.Join(' ', outputLines.Skip(start).Select(l => l.Trim()).Where(l => l.Length > 0));
        }
        else
        {
            detail = outputLines.Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
        }

        if (detail is not null && detail.Contains("Playlist not available or not accessible", StringComparison.OrdinalIgnoreCase))
        {
            return "Spotify nie udostępnia tej playlisty: jest prywatna, usunięta albo to osobista playlista " +
                   "generowana przez Spotify (np. Daily Mix). Ustaw ją jako publiczną albo skopiuj utwory do własnej playlisty. " +
                   $"(spotDL: {detail})";
        }

        return detail is null
            ? $"spotDL zakończył się kodem {exitCode} bez komunikatu."
            : $"spotDL nie odczytał playlisty (kod {exitCode}): {detail}";
    }

    private SpotDlToolPaths ResolveToolPaths() =>
        _toolPathResolver?.Resolve() ?? new SpotDlToolPaths(_spotDl.ExecutablePath, _spotDl.FfmpegPath);

    private void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Nie udało się usunąć folderu tymczasowego {Path}.", path);
        }
    }

    [GeneratedRegex(@"^\s*[A-Za-z_][A-Za-z0-9_.]*(Exception|Error):\s", RegexOptions.CultureInvariant)]
    private static partial Regex ExceptionLineRegex();
}
