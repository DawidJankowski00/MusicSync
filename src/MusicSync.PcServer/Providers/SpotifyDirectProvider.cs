using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MusicSync.Shared;

using MusicSync.PcServer.Localization;
using MusicSync.PcServer.Resources;
using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Providers;

/// <summary>
/// Settings of engine 2 (<see cref="DownloadEngine.SpotifyDirect"/>) loaded from the <c>SpotifyDirect</c> section
/// w lokalnym pliku <c>appsettings.Local.json</c>.
/// The default flags match Zotify (<c>https://github.com/zotify-dev/zotify</c>,
/// active fork <c>https://github.com/Googolplexed0/zotify</c>, Zlib license), based on librespot.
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
    /// Optional list of folders used instead of the PATH environment variable (used in tests for full isolation).
    /// </summary>
    public IReadOnlyList<string>? PathDirectories { get; set; }
}

/// <summary>
/// Expands a Spotify address (e.g. a playlist or an album) into a list of single track links,
/// so each track can be downloaded separately through <see cref="RateLimiter"/>.
/// </summary>
public interface ISpotifyTrackListResolver
{
    Task<IReadOnlyList<string>> ResolveTrackUrlsAsync(string url, CancellationToken cancellationToken = default);
}

/// <summary>
/// Default implementation without network requests (returns an empty list, which leads to the safe fallback).
/// </summary>
public sealed class NullSpotifyTrackListResolver : ISpotifyTrackListResolver
{
    public static NullSpotifyTrackListResolver Instance { get; } = new();

    public Task<IReadOnlyList<string>> ResolveTrackUrlsAsync(string url, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);
}

/// <summary>
/// Reads the track list from Spotify's public embed page (<c>open.spotify.com/embed/...</c> + <c>__NEXT_DATA__</c>).
/// For a single track (<c>/track/...</c>) it makes no HTTP request.
/// </summary>
public sealed partial class SpotifyEmbedTrackListResolver : ISpotifyTrackListResolver
{
    /// <summary>
    /// The embed page lists at most this many tracks (seen on two larger playlists) and does not say that it left some out,
    /// so a list this long may be cut.
    /// </summary>
    public const int MaxListedTracks = 100;

    private static readonly TimeSpan EmbedTimeout = TimeSpan.FromSeconds(15);

    [GeneratedRegex(
        @"<script\b[^>]*\bid\s*=\s*[""']__NEXT_DATA__[""'][^>]*>(?<json>.*?)</script>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex NextDataScriptRegex();

    [GeneratedRegex(
        @"(?:spotify:track:|https?://open\.spotify\.com/(?:intl-[a-z0-9-]+/)?track/)(?<id>[A-Za-z0-9]{22})",
        RegexOptions.CultureInvariant)]
    private static partial Regex TrackIdentifierRegex();

    private readonly HttpClient _httpClient;
    private readonly ILogger<SpotifyEmbedTrackListResolver> _logger;

    public SpotifyEmbedTrackListResolver(
        HttpClient httpClient,
        ILogger<SpotifyEmbedTrackListResolver>? logger = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _logger = logger ?? NullLogger<SpotifyEmbedTrackListResolver>.Instance;
    }

    public async Task<IReadOnlyList<string>> ResolveTrackUrlsAsync(string url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return [];
        }

        if (!IsSpotifyWebHost(uri.Host))
        {
            return [];
        }

        if (!TryParseSpotifyEntity(uri, out var entityType, out var entityId))
        {
            return [];
        }

        if (entityType == "track")
        {
            return [uri.ToString()];
        }

        if (entityType is not ("playlist" or "album"))
        {
            return [];
        }

        var embedUrl = $"https://open.spotify.com/embed/{entityType}/{entityId}";
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(EmbedTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, embedUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", "MusicSync/1.0 (+https://open.spotify.com)");

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Could not read the track list from the Spotify embed page ({Url}) — HTTP status {StatusCode}.",
                    embedUrl,
                    (int)response.StatusCode);
                return [];
            }

            var html = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            var tracks = ExtractTrackUrlsFromHtml(html);
            if (tracks.Count == 0)
            {
                _logger.LogWarning("The Spotify embed page ({Url}) has no track list (e.g. a private playlist).", embedUrl);
            }

            return tracks;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error while reading the track list from the Spotify embed page ({Url}).", embedUrl);
            return [];
        }
    }

    internal static IReadOnlyList<string> ExtractTrackUrlsFromHtml(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return [];
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();

        var nextDataMatch = NextDataScriptRegex().Match(html);
        if (nextDataMatch.Success)
        {
            var jsonPayload = nextDataMatch.Groups["json"].Value;
            ExtractFromNextDataJson(jsonPayload, seen, result);
        }

        if (result.Count == 0)
        {
            foreach (Match match in TrackIdentifierRegex().Matches(html))
            {
                AddTrackId(match.Groups["id"].Value, seen, result);
            }
        }

        return result;
    }

    private static void ExtractFromNextDataJson(string jsonPayload, HashSet<string> seen, List<string> result)
    {
        if (string.IsNullOrWhiteSpace(jsonPayload))
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(jsonPayload);
            if (!document.RootElement.TryGetProperty("props", out var props)
                || !props.TryGetProperty("pageProps", out var pageProps)
                || !pageProps.TryGetProperty("state", out var state)
                || !state.TryGetProperty("data", out var data)
                || !data.TryGetProperty("entity", out var entity)
                || !entity.TryGetProperty("trackList", out var trackList)
                || trackList.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var item in trackList.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("uri", out var uriProp))
                {
                    continue;
                }

                var uriText = uriProp.GetString();
                if (string.IsNullOrWhiteSpace(uriText))
                {
                    continue;
                }

                var match = TrackIdentifierRegex().Match(uriText);
                if (match.Success)
                {
                    AddTrackId(match.Groups["id"].Value, seen, result);
                }
            }
        }
        catch (JsonException)
        {
            // When the JSON is damaged, the caller uses the safe regex scan.
        }
    }

    private static void AddTrackId(string trackId, HashSet<string> seen, List<string> result)
    {
        if (string.IsNullOrWhiteSpace(trackId) || !seen.Add(trackId))
        {
            return;
        }

        result.Add($"https://open.spotify.com/track/{trackId}");
    }

    private static bool IsSpotifyWebHost(string host) =>
        string.Equals(host, "open.spotify.com", StringComparison.OrdinalIgnoreCase);

    private static bool TryParseSpotifyEntity(Uri uri, out string entityType, out string entityId)
    {
        entityType = string.Empty;
        entityId = string.Empty;

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var offset = segments.Length >= 3 && segments[0].StartsWith("intl-", StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;

        if (segments.Length - offset < 2)
        {
            return false;
        }

        entityType = segments[offset].ToLowerInvariant();
        entityId = segments[offset + 1];
        return !string.IsNullOrWhiteSpace(entityId);
    }
}

/// <summary>
/// Checks that the configured CLI tool (e.g. Zotify) and a non-empty session file exist on disk.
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
/// Engine 2 (<see cref="DownloadEngine.SpotifyDirect"/>): expands playlists/albums into single tracks
/// and runs the configured librespot-based CLI tool (Zotify by default) one track at a time
/// through <see cref="RateLimiter"/> with a random gap between tracks and streamed progress reports.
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
    private readonly IStreamingProcessRunner _processRunner;
    private readonly RateLimiter _rateLimiter;
    private readonly ISpotifyTrackListResolver _trackListResolver;
    private readonly IPlaylistReader? _playlistReader;
    private readonly ILogger<SpotifyDirectProvider> _logger;

    public SpotifyDirectProvider(
        SpotifyDirectOptions options,
        IStreamingProcessRunner processRunner,
        RateLimiter rateLimiter,
        ISpotifyTrackListResolver? trackListResolver = null,
        ILogger<SpotifyDirectProvider>? logger = null,
        IPlaylistReader? playlistReader = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _rateLimiter = rateLimiter ?? throw new ArgumentNullException(nameof(rateLimiter));
        _trackListResolver = trackListResolver ?? NullSpotifyTrackListResolver.Instance;
        _playlistReader = playlistReader;
        _availability = new SpotifyDirectAvailability(_options);
        _logger = logger ?? NullLogger<SpotifyDirectProvider>.Instance;
    }

    public DownloadEngine Engine => DownloadEngine.SpotifyDirect;

    public IReadOnlyList<string> BuildArguments(
        string url,
        string outputDirectory,
        string audioFormat,
        int? bulkWaitSecondsOverride = null)
    {
        var trimmedUrl = ValidateUrl(url);

        if (string.IsNullOrWhiteSpace(outputDirectory) || outputDirectory.Contains('\0'))
        {
            throw new ArgumentException("The output folder is invalid.", nameof(outputDirectory));
        }

        if (string.IsNullOrWhiteSpace(audioFormat) || !AudioFormatRegex().IsMatch(audioFormat.Trim()))
        {
            throw new ArgumentException($"Invalid audio format '{audioFormat}'.", nameof(audioFormat));
        }

        if (_options.Arguments is null || _options.Arguments.Length == 0)
        {
            throw new InvalidOperationException("The SpotifyDirect:Arguments section cannot be empty.");
        }

        var normalizedFormat = audioFormat.Trim().ToLowerInvariant();
        var credentialsPath = _options.CredentialsPath?.Trim() ?? string.Empty;
        var bulkWait = bulkWaitSecondsOverride ?? (int)Math.Ceiling(Math.Max(0, _options.MinDelaySeconds));
        var bulkWaitSeconds = Math.Max(0, bulkWait).ToString(CultureInfo.InvariantCulture);

        var result = new List<string>(_options.Arguments.Length);
        foreach (var template in _options.Arguments)
        {
            // Only known MusicSync markers are expanded; Zotify templates stay (e.g. {artist}, {song_name}, {ext}).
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
        BuildArguments(url, outputDirectory, audioFormat);
        var trimmedUrl = url.Trim();

        if (!_availability.IsAvailable() || !_availability.TryResolveExecutable(out var resolvedExecutable))
        {
            return new DownloadResult(
                DownloadOutcome.Failed,
                0,
                ServerMessages.SpotifyDirectNotConfigured);
        }

        Directory.CreateDirectory(outputDirectory);

        var resolvedTracks = await _trackListResolver.ResolveTrackUrlsAsync(trimmedUrl, cancellationToken)
            .ConfigureAwait(false);
        string? listProblem = null;
        if (resolvedTracks.Count >= SpotifyEmbedTrackListResolver.MaxListedTracks)
        {
            (resolvedTracks, listProblem) = await CompleteTrackListAsync(trimmedUrl, resolvedTracks, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        var progressGate = new Lock();
        var succeededTracks = 0;
        var lastMessage = ServerMessages.SpotifyDirectStarted;

        if (resolvedTracks.Count == 0)
        {
            // When the list could not be split (e.g. a private playlist), the CLI runs once with a random --bulk-wait-time.
            var sampledBulkWaitSeconds = (int)Math.Round(_rateLimiter.SampleDelay().TotalSeconds);
            _logger.LogWarning(
                "Could not split '{Url}' into single tracks — running one Zotify process (--bulk-wait-time={BulkWaitSeconds}).",
                trimmedUrl,
                sampledBulkWaitSeconds);

            var fallbackArgs = BuildArguments(trimmedUrl, outputDirectory, audioFormat, sampledBulkWaitSeconds);
            var fallbackRun = await _rateLimiter.ExecuteAsync(
                    ct => RunSingleProcessAsync(resolvedExecutable, fallbackArgs, outputDirectory, expectedTotal: 0, progressGate, progress, ct),
                    cancellationToken)
                .ConfigureAwait(false);

            FlattenAudioSubdirectories(outputDirectory);
            var fallbackReady = CountReadyAudioFiles(outputDirectory);
            progress?.Report(new DownloadProgress(fallbackReady, fallbackReady, fallbackRun.Message));

            return new DownloadResult(
                DetermineOutcome(fallbackRun.Success ? 1 : 0, totalTracks: 1, fallbackReady),
                fallbackReady,
                fallbackRun.Message);
        }

        var expectedTotal = resolvedTracks.Count;
        foreach (var trackUrl in resolvedTracks)
        {
            var trackArgs = BuildArguments(trackUrl, outputDirectory, audioFormat);
            var run = await _rateLimiter.ExecuteAsync(
                    ct => RunSingleProcessAsync(resolvedExecutable, trackArgs, outputDirectory, expectedTotal, progressGate, progress, ct),
                    cancellationToken)
                .ConfigureAwait(false);

            if (run.Success)
            {
                succeededTracks++;
            }

            FlattenAudioSubdirectories(outputDirectory);
            lastMessage = run.Message;
            var readyNow = CountReadyAudioFiles(outputDirectory);
            progress?.Report(new DownloadProgress(Math.Max(expectedTotal, readyNow), readyNow, lastMessage));
        }

        var totalReady = CountReadyAudioFiles(outputDirectory);
        var outcome = DetermineOutcome(succeededTracks, expectedTotal, totalReady);
        if (listProblem is not null)
        {
            lastMessage = ServerCulture.Format(ServerMessages.SpotifyDirectListIncomplete, resolvedTracks.Count, listProblem);
            outcome = outcome == DownloadOutcome.Completed ? DownloadOutcome.PartiallyCompleted : outcome;
        }

        return new DownloadResult(outcome, Math.Max(expectedTotal, totalReady), lastMessage);
    }

    /// <summary>
    /// Replaces a list that may be cut with the full one. A playlist is read with spotDL; when that fails, the known tracks
    /// stay together with the reason. An album goes to the tool as a whole (empty list), because it cannot be read that way.
    /// </summary>
    private async Task<(IReadOnlyList<string> Tracks, string? Problem)> CompleteTrackListAsync(
        string url,
        IReadOnlyList<string> listedTracks,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (PlaylistSnapshotParser.TryGetCanonicalPlaylistUrl(url) is not { } playlistUrl)
        {
            return ([], null);
        }

        if (_playlistReader is null)
        {
            return (listedTracks, ServerMessages.SpotifyDirectNoListReader);
        }

        progress?.Report(new DownloadProgress(
            listedTracks.Count,
            0,
            ServerCulture.Format(ServerMessages.SpotifyDirectReadingFullList, SpotifyEmbedTrackListResolver.MaxListedTracks)));
        try
        {
            var snapshot = await _playlistReader.ReadAsync(playlistUrl, cancellationToken).ConfigureAwait(false);
            if (snapshot.Tracks.Count == 0)
            {
                return (listedTracks, ServerMessages.SnapshotNoTrackList);
            }

            // The listed tracks come from Spotify itself, so keep one that spotDL did not return.
            var tracks = snapshot.Tracks
                .Select(track => $"https://open.spotify.com/track/{track.TrackId}")
                .Concat(listedTracks)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            return (tracks, null);
        }
        catch (PlaylistReadException ex)
        {
            _logger.LogWarning(ex, "Could not read the full track list of {Url}; only the first {Count} tracks are known.", url, listedTracks.Count);
            return (listedTracks, ex.Message);
        }
    }

    private async Task<SingleRunResult> RunSingleProcessAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        string outputDirectory,
        int expectedTotal,
        Lock progressGate,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        string? streamedLastLine = null;
        try
        {
            var runResult = await _processRunner.RunAsync(
                    executablePath,
                    arguments,
                    outputDirectory,
                    line =>
                    {
                        int readyNow;
                        int snapshotTotal;

                        lock (progressGate)
                        {
                            streamedLastLine = line;
                            readyNow = CountReadyAudioFiles(outputDirectory);
                            snapshotTotal = Math.Max(expectedTotal, readyNow);
                        }

                        progress?.Report(new DownloadProgress(snapshotTotal, readyNow, line));
                    },
                    cancellationToken)
                .ConfigureAwait(false);

            var message = streamedLastLine
                          ?? runResult.LastOutputLine
                          ?? runResult.LastErrorLine
                          ?? (runResult.ExitCode == 0
                              ? ServerMessages.SpotifyDirectFinished
                              : ServerCulture.Format(ServerMessages.SpotifyDirectExitCode, runResult.ExitCode));

            return new SingleRunResult(runResult.ExitCode == 0, message);
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
        {
            _logger.LogWarning(ex, "Could not start the Spotify Direct tool ({Executable}).", executablePath);
            return new SingleRunResult(false, ServerCulture.Format(ServerMessages.SpotifyDirectProgramNotFound, executablePath));
        }
    }

    internal static void FlattenAudioSubdirectories(string outputDirectory)
    {
        if (!Directory.Exists(outputDirectory))
        {
            return;
        }

        var rootFullPath = Path.GetFullPath(outputDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        var nestedAudioFiles = Directory.EnumerateFiles(outputDirectory, "*", SearchOption.AllDirectories)
            .Where(path =>
            {
                var parentDir = Path.GetDirectoryName(Path.GetFullPath(path))
                    ?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return !string.Equals(parentDir, rootFullPath, StringComparison.OrdinalIgnoreCase)
                       && AllowedAudioExtensions.Contains(Path.GetExtension(path));
            })
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var sourcePath in nestedAudioFiles)
        {
            var fileName = Path.GetFileName(sourcePath);
            var targetPath = ResolveUniqueDestinationPath(outputDirectory, fileName);
            File.Move(sourcePath, targetPath);
        }

        // Delete empty subfolders, deepest first, so no leftovers of Zotify templates remain.
        var subdirectories = Directory.EnumerateDirectories(outputDirectory, "*", SearchOption.AllDirectories)
            .OrderByDescending(dir => dir.Length)
            .ToList();

        foreach (var dir in subdirectories)
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir);
                }
            }
            catch (IOException)
            {
                // Best effort to clean up empty subfolders.
            }
            catch (UnauthorizedAccessException)
            {
                // Best effort to clean up empty subfolders.
            }
        }
    }

    private static string ResolveUniqueDestinationPath(string outputDirectory, string fileName)
    {
        var candidate = Path.Combine(outputDirectory, fileName);
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        var counter = 2;
        while (true)
        {
            candidate = Path.Combine(outputDirectory, $"{stem} ({counter}){ext}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }

            counter++;
        }
    }

    private static string ValidateUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException("The URL cannot be empty.", nameof(url));
        }

        var trimmed = url.Trim();
        if (trimmed.Contains('\r') || trimmed.Contains('\n') || trimmed.Contains('\0'))
        {
            throw new ArgumentException("The URL contains control characters that are not allowed.", nameof(url));
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsedUri)
            || (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"Unsupported URL '{url}'. Expected http:// or https://.", nameof(url));
        }

        return trimmed;
    }

    private static DownloadOutcome DetermineOutcome(int succeededTracks, int totalTracks, int readyFiles)
    {
        if (succeededTracks == totalTracks && readyFiles > 0)
        {
            return DownloadOutcome.Completed;
        }

        return succeededTracks > 0 || readyFiles > 0
            ? DownloadOutcome.PartiallyCompleted
            : DownloadOutcome.Failed;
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
/// Registers the settings, availability, rate limiter, playlist resolver and <see cref="SpotifyDirectProvider"/> in DI.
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
                "SpotifyDirect:MaxDelaySeconds must be greater than or equal to SpotifyDirect:MinDelaySeconds and not negative.")
            .ValidateOnStart();

        services.AddHttpClient();
        services.AddSingleton<SpotifyDirectAvailability>();
        services.TryAddSingleton<IStreamingProcessRunner, ProcessRunner>();
        services.TryAddSingleton<ISpotifyTrackListResolver>(sp => new SpotifyEmbedTrackListResolver(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(),
            sp.GetService<ILogger<SpotifyEmbedTrackListResolver>>()));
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
            sp.GetRequiredService<IStreamingProcessRunner>(),
            sp.GetRequiredService<RateLimiter>(),
            sp.GetRequiredService<ISpotifyTrackListResolver>(),
            sp.GetService<ILogger<SpotifyDirectProvider>>(),
            sp.GetService<IPlaylistReader>()));

        services.AddKeyedSingleton<IDownloadProvider>(
            DownloadEngine.SpotifyDirect,
            (sp, _) => sp.GetRequiredService<SpotifyDirectProvider>());

        return services;
    }
}
