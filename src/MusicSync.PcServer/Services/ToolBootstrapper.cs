using System.ComponentModel;
using System.IO.Compression;
using Microsoft.Extensions.Logging;
using MusicSync.PcServer.Localization;
using MusicSync.PcServer.Resources;
using Microsoft.Extensions.Logging.Abstractions;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Detects the CLI tools (yt-dlp, FFmpeg, spotDL), downloads missing binaries with SHA-256 verification
/// and runs their updates.
/// </summary>
public sealed partial class ToolBootstrapper : IToolUpdateRunner
{
    private static readonly string[] YtDlpLocalCandidates = ["yt-dlp.exe", "yt-dlp"];
    private static readonly string[] YtDlpPathNames = ["yt-dlp.exe", "yt-dlp"];
    private static readonly string[] YtDlpVersionArgs = ["--version"];

    private static readonly string[] FfmpegLocalCandidates =
    [
        "ffmpeg.exe",
        Path.Combine("ffmpeg", "bin", "ffmpeg.exe"),
        Path.Combine("ffmpeg", "ffmpeg.exe"),
        "ffmpeg",
        Path.Combine("ffmpeg", "bin", "ffmpeg")
    ];
    private static readonly string[] FfmpegPathNames = ["ffmpeg.exe", "ffmpeg"];
    // FFmpeg returns exit code 1 for "--version"; a single dash "-version" is required.
    private static readonly string[] FfmpegVersionArgs = ["-version"];

    private static readonly string[] SpotDlLocalCandidates = ["spotdl.exe", "spotdl"];
    private static readonly string[] SpotDlPathNames = ["spotdl.exe", "spotdl"];
    private static readonly string[] SpotDlVersionArgs = ["--version"];

    private static readonly string[] PipPathNames = ["pip.exe", "pip", "pip3.exe", "pip3"];

    private static readonly HashSet<string> AllowedFfmpegArchiveBinaries = new(StringComparer.OrdinalIgnoreCase)
    {
        "ffmpeg.exe",
        "ffprobe.exe",
        "ffmpeg",
        "ffprobe"
    };

    private readonly HttpClient _httpClient;
    private readonly ToolBootstrapperOptions _options;
    private readonly IToolProcessRunner _processRunner;
    private readonly ILogger<ToolBootstrapper> _logger;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ProbeCacheEntry> _probeCache =
        new(StringComparer.OrdinalIgnoreCase);

    public ToolBootstrapper(
        HttpClient httpClient,
        ToolBootstrapperOptions options,
        IToolProcessRunner? processRunner = null,
        ILogger<ToolBootstrapper>? logger = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _processRunner = processRunner ?? new SystemToolProcessRunner();
        _logger = logger ?? NullLogger<ToolBootstrapper>.Instance;
    }

    public async Task<ToolBootstrapReport> DetectAsync(CancellationToken cancellationToken = default)
    {
        var ytDlp = await DetectToolAsync(
            "yt-dlp",
            YtDlpLocalCandidates,
            YtDlpPathNames,
            YtDlpVersionArgs,
            missingMessage: ServerMessages.YtDlpNotFound,
            cancellationToken).ConfigureAwait(false);

        var ffmpeg = await DetectToolAsync(
            "ffmpeg",
            FfmpegLocalCandidates,
            FfmpegPathNames,
            FfmpegVersionArgs,
            missingMessage: ServerMessages.FfmpegNotFound,
            cancellationToken).ConfigureAwait(false);

        var spotDl = await DetectToolAsync(
            "spotdl",
            SpotDlLocalCandidates,
            SpotDlPathNames,
            SpotDlVersionArgs,
            missingMessage: _options.SpotDlStandaloneDownload ? ServerMessages.SpotDlMissingStandalone : ServerMessages.SpotDlMissingPip,
            cancellationToken).ConfigureAwait(false);

        return new ToolBootstrapReport(ytDlp, ffmpeg, spotDl);
    }

    public async Task<ToolBootstrapReport> EnsureToolsAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_options.ToolsDirectory);

        var detected = await DetectAsync(cancellationToken).ConfigureAwait(false);
        var ytDlp = detected.YtDlp;
        var ffmpeg = detected.Ffmpeg;
        var spotDl = detected.SpotDl;

        if (!ytDlp.IsAvailable && _options.DownloadMissingBinaries)
        {
            ytDlp = await DownloadYtDlpAsync(cancellationToken).ConfigureAwait(false);
        }

        if (!ffmpeg.IsAvailable && _options.DownloadMissingBinaries)
        {
            ffmpeg = await DownloadFfmpegAsync(cancellationToken).ConfigureAwait(false);
        }

        if (!_options.DownloadMissingBinaries)
        {
            foreach (var missing in new[] { ytDlp, ffmpeg }.Where(t => !t.IsAvailable))
            {
                _logger.LogWarning(
                    "{Tool} was not found in {ToolsDirectory} or on PATH and is not downloaded on this system " +
                    "(Tools:DownloadMissingBinaries = false). Install it in the system or the image, e.g. {Hint}.",
                    missing.Name,
                    _options.ToolsDirectory,
                    missing.Name == "ffmpeg" ? "apt install ffmpeg" : "pip install yt-dlp");
            }
        }

        if (!spotDl.IsAvailable && _options.SpotDlStandaloneDownload)
        {
            spotDl = await TryDownloadStandaloneSpotDlAsync(cancellationToken).ConfigureAwait(false);
        }

        if (!spotDl.IsAvailable)
        {
            _logger.LogWarning("{Message}", spotDl.Message);
        }

        return new ToolBootstrapReport(ytDlp, ffmpeg, spotDl);
    }

    public async Task<ToolUpdateReport> UpdateToolsAsync(CancellationToken cancellationToken = default)
    {
        var detected = await DetectAsync(cancellationToken).ConfigureAwait(false);

        var ytDlpExecutable = detected.YtDlp.IsAvailable && !string.IsNullOrWhiteSpace(detected.YtDlp.ExecutablePath)
            ? detected.YtDlp.ExecutablePath
            : "yt-dlp";

        var ytDlpResult = await RunUpdateCommandAsync(
            "yt-dlp",
            ytDlpExecutable,
            ["-U"],
            missingHint: ServerMessages.YtDlpNotAvailable,
            cancellationToken).ConfigureAwait(false);

        // A standalone spotDL (from tools/, or still missing) is replaced with a newer file from the spotDL releases;
        // a spotDL found on PATH is a pip install, so pip keeps updating it.
        if (_options.SpotDlStandaloneDownload && detected.SpotDl.Source != ToolSource.SystemPath)
        {
            var standaloneResult = await UpdateStandaloneSpotDlAsync(detected.SpotDl, cancellationToken).ConfigureAwait(false);
            return new ToolUpdateReport(ytDlpResult, standaloneResult);
        }

        var pipExecutable = FindExecutableInPath(PipPathNames) ?? "pip";
        var spotDlResult = await RunUpdateCommandAsync(
            "spotdl",
            pipExecutable,
            ["install", "-U", "spotdl"],
            missingHint: ServerMessages.PipNotFound,
            cancellationToken).ConfigureAwait(false);

        return new ToolUpdateReport(ytDlpResult, spotDlResult);
    }

    private async Task<ToolInfo> DetectToolAsync(
        string toolName,
        IReadOnlyList<string> localCandidates,
        IReadOnlyList<string> pathFileNames,
        IReadOnlyList<string> versionArgs,
        string missingMessage,
        CancellationToken cancellationToken)
    {
        foreach (var relativeCandidate in localCandidates)
        {
            var fullPath = Path.Combine(_options.ToolsDirectory, relativeCandidate);
            var probed = await ProbeExecutableAsync(toolName, fullPath, versionArgs, ToolSource.LocalTools, cancellationToken)
                .ConfigureAwait(false);
            if (probed is not null)
            {
                return probed;
            }
        }

        if (_options.SearchPath)
        {
            foreach (var dir in GetPathDirectories())
            {
                foreach (var fileName in pathFileNames)
                {
                    var candidate = Path.Combine(dir, fileName);
                    var probed = await ProbeExecutableAsync(toolName, candidate, versionArgs, ToolSource.SystemPath, cancellationToken)
                        .ConfigureAwait(false);
                    if (probed is not null)
                    {
                        return probed;
                    }
                }
            }
        }

        return new ToolInfo(toolName, IsAvailable: false, ExecutablePath: null, Version: null, ToolSource.None, missingMessage);
    }

    private async Task<ToolInfo?> ProbeExecutableAsync(
        string toolName,
        string executablePath,
        IReadOnlyList<string> versionArgs,
        ToolSource source,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(executablePath))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(executablePath);
        var stamp = GetFileStamp(fullPath);

        // Standalone exes (spotDL, yt-dlp) take a few seconds to start, and /api/health checks the tools on every
        // request. The version of an unchanged file is remembered; a new or replaced file is checked again.
        if (stamp is not null &&
            _probeCache.TryGetValue(fullPath, out var cached) &&
            cached.Stamp == stamp.Value)
        {
            return new ToolInfo(toolName, IsAvailable: true, fullPath, cached.Version, source);
        }

        try
        {
            var output = await _processRunner.RunAsync(executablePath, versionArgs, workingDirectory: null, cancellationToken)
                .ConfigureAwait(false);

            if (output.ExitCode != 0)
            {
                _logger.LogDebug("Probing {Tool} at {Path} exited with {ExitCode}.", toolName, executablePath, output.ExitCode);
                _probeCache.TryRemove(fullPath, out _);
                return null;
            }

            var version = ExtractFirstLine(output.StandardOutput) ?? ExtractFirstLine(output.StandardError);
            if (stamp is not null)
            {
                _probeCache[fullPath] = new ProbeCacheEntry(stamp.Value, version);
            }

            return new ToolInfo(toolName, IsAvailable: true, fullPath, version, source);
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Probing {Tool} at {Path} failed.", toolName, executablePath);
            return null;
        }
    }

    private async Task<ToolInfo> DownloadYtDlpAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Downloading yt-dlp from {Url}...", _options.YtDlpDownloadUrl);

        var checksums = await DownloadStringAsync(_options.YtDlpChecksumsUrl, cancellationToken).ConfigureAwait(false);
        var expectedSha = ToolChecksumVerifier.ParseExpectedSha256(checksums, _options.YtDlpAssetName);

        var tempPath = Path.Combine(_options.ToolsDirectory, $"yt-dlp.{Guid.NewGuid():N}.tmp");
        var finalPath = Path.GetFullPath(Path.Combine(_options.ToolsDirectory, "yt-dlp.exe"));

        try
        {
            await DownloadToFileAsync(_options.YtDlpDownloadUrl, tempPath, cancellationToken).ConfigureAwait(false);
            await ToolChecksumVerifier.VerifyFileAsync(tempPath, expectedSha, _options.YtDlpAssetName, cancellationToken)
                .ConfigureAwait(false);

            File.Move(tempPath, finalPath, overwrite: true);
        }
        finally
        {
            DeleteIfExists(tempPath);
        }

        var probed = await ProbeExecutableAsync("yt-dlp", finalPath, YtDlpVersionArgs, ToolSource.Downloaded, cancellationToken)
            .ConfigureAwait(false);

        return probed ?? new ToolInfo("yt-dlp", IsAvailable: true, finalPath, Version: null, ToolSource.Downloaded);
    }

    private async Task<ToolInfo> DownloadFfmpegAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Downloading FFmpeg from {Url}...", _options.FfmpegDownloadUrl);

        var checksums = await DownloadStringAsync(_options.FfmpegChecksumsUrl, cancellationToken).ConfigureAwait(false);
        var expectedSha = ToolChecksumVerifier.ParseExpectedSha256(checksums, _options.FfmpegAssetName);

        var tempZipPath = Path.Combine(_options.ToolsDirectory, $"ffmpeg.{Guid.NewGuid():N}.tmp.zip");
        // Extract to a temporary folder in tools/ (the same disk); only finished files go to tools/ffmpeg/bin,
        // through File.Move. Jobs check tools/ffmpeg/bin/ffmpeg.exe at every
        // start (SpotDlToolPathResolver), so they must not see a file while it is being written.
        var stagingDir = Path.GetFullPath(Path.Combine(_options.ToolsDirectory, $"ffmpeg.{Guid.NewGuid():N}.tmp"));
        var stagingDirPrefix = stagingDir + Path.DirectorySeparatorChar;
        var binDir = Path.GetFullPath(Path.Combine(_options.ToolsDirectory, "ffmpeg", "bin"));

        string installedFfmpegPath;

        try
        {
            await DownloadToFileAsync(_options.FfmpegDownloadUrl, tempZipPath, cancellationToken).ConfigureAwait(false);
            await ToolChecksumVerifier.VerifyFileAsync(tempZipPath, expectedSha, _options.FfmpegAssetName, cancellationToken)
                .ConfigureAwait(false);

            Directory.CreateDirectory(stagingDir);

            var staged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var archive = ZipFile.OpenRead(tempZipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name) || !AllowedFfmpegArchiveBinaries.Contains(entry.Name))
                    {
                        continue;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    var stagedPath = Path.GetFullPath(Path.Combine(stagingDir, entry.Name));
                    if (!stagedPath.StartsWith(stagingDirPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"Archive entry '{entry.FullName}' escapes target directory.");
                    }

                    entry.ExtractToFile(stagedPath, overwrite: true);
                    staged[entry.Name] = stagedPath;
                }
            }

            var ffmpegName = staged.ContainsKey("ffmpeg.exe") ? "ffmpeg.exe"
                : staged.ContainsKey("ffmpeg") ? "ffmpeg"
                : null;
            if (ffmpegName is null)
            {
                throw new InvalidDataException($"Archive '{_options.FfmpegAssetName}' did not contain an ffmpeg executable.");
            }

            // ffmpeg last: once it appears in bin/, the whole set is in place.
            Directory.CreateDirectory(binDir);
            foreach (var (name, stagedPath) in staged.OrderBy(pair => string.Equals(pair.Key, ffmpegName, StringComparison.OrdinalIgnoreCase)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(stagedPath, Path.Combine(binDir, name), overwrite: true);
            }

            installedFfmpegPath = Path.Combine(binDir, ffmpegName);
        }
        finally
        {
            DeleteIfExists(tempZipPath);
            DeleteDirectoryIfExists(stagingDir);
        }

        var probed = await ProbeExecutableAsync("ffmpeg", installedFfmpegPath, FfmpegVersionArgs, ToolSource.Downloaded, cancellationToken)
            .ConfigureAwait(false);

        return probed ?? new ToolInfo("ffmpeg", IsAvailable: true, installedFfmpegPath, Version: null, ToolSource.Downloaded);
    }

    private async Task<ToolCommandResult> RunUpdateCommandAsync(
        string toolName,
        string executable,
        IReadOnlyList<string> arguments,
        string missingHint,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _processRunner.RunAsync(executable, arguments, workingDirectory: null, cancellationToken)
                .ConfigureAwait(false);

            var combinedOutput = CombineOutput(result.StandardOutput, result.StandardError);
            if (result.ExitCode == 0)
            {
                return new ToolCommandResult(toolName, Succeeded: true, result.ExitCode, combinedOutput);
            }

            var errorMessage = string.IsNullOrWhiteSpace(result.StandardError)
                ? ServerCulture.Format(ServerMessages.ToolUpdateExitCode, toolName, result.ExitCode)
                : result.StandardError.Trim();

            return new ToolCommandResult(toolName, Succeeded: false, result.ExitCode, combinedOutput, errorMessage);
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
        {
            _logger.LogWarning(ex, "Could not start the update of tool {Tool}.", toolName);
            return new ToolCommandResult(toolName, Succeeded: false, ExitCode: -1, Output: string.Empty, ErrorMessage: missingHint);
        }
    }

    private async Task<string> DownloadStringAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task DownloadToFileAsync(string url, string destinationPath, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var fileStream = File.Create(destinationPath);
        await sourceStream.CopyToAsync(fileStream, cancellationToken).ConfigureAwait(false);
    }

    private string? FindExecutableInPath(IReadOnlyList<string> fileNames)
    {
        if (!_options.SearchPath)
        {
            return null;
        }

        foreach (var dir in GetPathDirectories())
        {
            foreach (var fileName in fileNames)
            {
                var candidate = Path.Combine(dir, fileName);
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
        }

        return null;
    }

    private IEnumerable<string> GetPathDirectories()
    {
        if (_options.PathDirectories is not null)
        {
            return _options.PathDirectories.Where(d => !string.IsNullOrWhiteSpace(d));
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return [];
        }

        return pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static string? ExtractFirstLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0)
            {
                return trimmed;
            }
        }

        return null;
    }

    private static string CombineOutput(string stdout, string stderr)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return stderr.Trim();
        }

        if (string.IsNullOrWhiteSpace(stderr))
        {
            return stdout.Trim();
        }

        return $"{stdout.Trim()}{Environment.NewLine}{stderr.Trim()}";
    }

    private static (DateTime WriteTimeUtc, long Length)? GetFileStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed record ProbeCacheEntry((DateTime WriteTimeUtc, long Length) Stamp, string? Version);

    private static void DeleteDirectoryIfExists(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Cleaning up the temporary folder should not hide the original error.
        }
    }

    private static void DeleteIfExists(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Cleaning up the temporary file should not hide the original error.
        }
    }
}
