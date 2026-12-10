using System.ComponentModel;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MusicSync.PcServer.Providers;
using MusicSync.Shared;

using MusicSync.PcServer.Localization;
using MusicSync.PcServer.Resources;

namespace MusicSync.PcServer.Services;

/// <summary>Settings for reading playlist contents (section <c>PlaylistSnapshot</c>).</summary>
public sealed class PlaylistSnapshotOptions
{
    public const string SectionName = "PlaylistSnapshot";

    /// <summary>
    /// Time limit of one read. spotDL uses shared access to Spotify, which is often throttled:
    /// measured 40 s for 3 tracks and ~4 min for 50, so the limit is large.
    /// </summary>
    public double ReadTimeoutMinutes { get; set; } = 15;

    /// <summary>How long ready playlist contents are returned from memory without reading again.</summary>
    public double CacheMinutes { get; set; } = 10;

    /// <summary>How long a read error is remembered (so the phone does not start spotDL over and over).</summary>
    public double FailureCacheSeconds { get; set; } = 60;

    public TimeSpan ReadTimeout => TimeSpan.FromMinutes(ReadTimeoutMinutes);

    public TimeSpan CacheDuration => TimeSpan.FromMinutes(CacheMinutes);

    public TimeSpan FailureCacheDuration => TimeSpan.FromSeconds(FailureCacheSeconds);
}

/// <summary>Reads the current contents of a playlist without downloading audio.</summary>
public interface IPlaylistReader
{
    /// <param name="canonicalUrl">Adres z <see cref="PlaylistSnapshotParser.TryGetCanonicalPlaylistUrl"/>.</param>
    /// <exception cref="PlaylistReadException">When spotDL could not read the playlist.</exception>
    Task<PlaylistSnapshotResponse> ReadAsync(string canonicalUrl, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs <c>spotdl save {url} --save-file {file} --lyrics</c> in a temporary folder and parses the result.
/// An empty <c>--lyrics</c> turns off the lyrics search (Genius/AZLyrics/Musixmatch), which is on by default
/// for <c>save</c> and only makes the read longer.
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
                    ServerCulture.Format(ServerMessages.PlaylistReadTimeout, Math.Round(_options.ReadTimeout.TotalMinutes)));
            }
            catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
            {
                _logger.LogWarning(ex, "Could not start spotDL ({Executable}).", toolPaths.ExecutablePath);
                throw new PlaylistReadException(
                    ServerCulture.Format(ServerMessages.SpotDlProgramNotFound, toolPaths.ExecutablePath), ex);
            }

            string[] output;
            lock (lines)
            {
                output = [.. lines];
            }

            if (result.ExitCode != 0 || !File.Exists(saveFile))
            {
                var reason = DescribeFailure(output, result.ExitCode);
                _logger.LogWarning("spotDL could not read playlist {Url}: {Reason}", canonicalUrl, reason);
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
    /// A readable failure reason from spotDL's output. A Python error looks like "SpotifyException: text", and rich
    /// wraps it over several lines, so take the last such line together with its continuation.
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
            return ServerCulture.Format(ServerMessages.PlaylistNotAvailable, detail);
        }

        return detail is null
            ? ServerCulture.Format(ServerMessages.SpotDlExitNoMessage, exitCode)
            : ServerCulture.Format(ServerMessages.SpotDlReadFailed, exitCode, detail);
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
            _logger.LogDebug(ex, "Could not delete temporary folder {Path}.", path);
        }
    }

    [GeneratedRegex(@"^\s*[A-Za-z_][A-Za-z0-9_.]*(Exception|Error):\s", RegexOptions.CultureInvariant)]
    private static partial Regex ExceptionLineRegex();
}
