namespace MusicSync.PcServer.Configuration;

/// <summary>
/// Rozwiązywanie katalogu konfiguracji użytkownika (%APPDATA%\MusicSync) oraz domyślnego folderu roboczego
/// pobrań (%LOCALAPPDATA%\MusicSync\downloads, gdy katalog aplikacji nie jest zapisywalny — np. w Program Files).
/// </summary>
public static class ServerPaths
{
    public const string AppFolderName = "MusicSync";

    public const string ConfigDirectoryEnvVar = "MUSICSYNC_CONFIG_DIR";

    /// <summary>
    /// One folder for all server data (home server, container): settings (<c>appsettings.Local.json</c>,
    /// paired devices, admin password), <c>downloads</c> and <c>tools</c>. Not set on Windows by default, where the
    /// paths stay <c>%APPDATA%\MusicSync</c> and the program or <c>%LOCALAPPDATA%</c> folders.
    /// </summary>
    public const string DataDirectoryEnvVar = "MUSICSYNC_DATA_DIR";

    /// <summary>HTTP port on all interfaces; overrides <c>Server:Port</c>.</summary>
    public const string PortEnvVar = "MUSICSYNC_PORT";

    /// <summary>Full listen addresses (e.g. <c>http://0.0.0.0:5222;http://[::]:5222</c>); overrides the port.</summary>
    public const string UrlsEnvVar = "MUSICSYNC_URLS";

    public const string LocalSettingsFileName = "appsettings.Local.json";

    public const int DefaultPort = 5222;

    public const int DefaultDiscoveryPort = 5223;

    public static string GetConfigDirectory(string? overrideDirectory = null, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
        {
            return overrideDirectory;
        }

        var fromEnv = environment(ConfigDirectoryEnvVar);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return fromEnv;
        }

        if (GetDataDirectory(environment) is { } dataDirectory)
        {
            return dataDirectory;
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            AppFolderName);
    }

    /// <summary>The folder from <see cref="DataDirectoryEnvVar"/>, or null when it is not set.</summary>
    public static string? GetDataDirectory(Func<string, string?>? environment = null)
    {
        var value = (environment ?? Environment.GetEnvironmentVariable)(DataDirectoryEnvVar);
        return string.IsNullOrWhiteSpace(value) ? null : Path.GetFullPath(value.Trim());
    }

    /// <summary>
    /// Configuration values from the environment that override <c>appsettings</c>: <see cref="PortEnvVar"/> becomes
    /// <c>Server:Port</c>. A port that is not a number 1–65535 stops the start with a clear message.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> GetEnvironmentOverrides(Func<string, string?>? environment = null)
    {
        var overrides = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var port = (environment ?? Environment.GetEnvironmentVariable)(PortEnvVar);
        if (!string.IsNullOrWhiteSpace(port))
        {
            if (!int.TryParse(port.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                || parsed is < 1 or > 65535)
            {
                throw new InvalidOperationException($"{PortEnvVar} must be a port number 1-65535, not '{port}'.");
            }

            overrides["Server:Port"] = parsed.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return overrides;
    }

    /// <summary>The listen addresses from <see cref="UrlsEnvVar"/>, or null when it is not set.</summary>
    public static string? GetUrlsOverride(Func<string, string?>? environment = null)
    {
        var value = (environment ?? Environment.GetEnvironmentVariable)(UrlsEnvVar);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public static string GetUserSettingsFilePath(string? configDirectory = null) =>
        Path.Combine(GetConfigDirectory(configDirectory), LocalSettingsFileName);

    public static string GetDefaultLocalAppDataDownloadsDirectory(string? localAppDataRoot = null) =>
        GetDefaultLocalAppDataSubdirectory("downloads", localAppDataRoot);

    public static string GetDefaultLocalAppDataToolsDirectory(string? localAppDataRoot = null) =>
        GetDefaultLocalAppDataSubdirectory("tools", localAppDataRoot);

    /// <summary>
    /// Gdy katalog obok pliku wykonywalnego jest zapisywalny (wersja przenośna / uruchomienie deweloperskie),
    /// domyślny katalog roboczy to <c>&lt;baseDirectory&gt;\downloads</c>. W przeciwnym razie (np. instalacja w Program Files)
    /// zwraca <c>%LOCALAPPDATA%\MusicSync\downloads</c>.
    /// </summary>
    public static string ResolveDefaultWorkDirectory(
        string baseDirectory,
        string? localAppDataRoot = null,
        Func<string, bool>? isWritable = null,
        string? dataDirectory = null) =>
        ResolveDefaultUserWritableDirectory(baseDirectory, "downloads", localAppDataRoot, isWritable, dataDirectory);

    /// <summary>
    /// Gdy katalog obok pliku wykonywalnego jest zapisywalny (wersja przenośna / uruchomienie deweloperskie),
    /// domyślny katalog narzędzi (yt-dlp, FFmpeg, spotDL) to <c>&lt;baseDirectory&gt;\tools</c>. W przeciwnym razie
    /// (np. instalacja w Program Files bez praw administratora) zwraca <c>%LOCALAPPDATA%\MusicSync\tools</c>.
    /// </summary>
    public static string ResolveDefaultToolsDirectory(
        string baseDirectory,
        string? localAppDataRoot = null,
        Func<string, bool>? isWritable = null,
        string? dataDirectory = null) =>
        ResolveDefaultUserWritableDirectory(baseDirectory, "tools", localAppDataRoot, isWritable, dataDirectory);

    private static string GetDefaultLocalAppDataSubdirectory(string subDirectory, string? localAppDataRoot)
    {
        var root = string.IsNullOrWhiteSpace(localAppDataRoot)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : localAppDataRoot;

        return Path.Combine(root, AppFolderName, subDirectory);
    }

    private static string ResolveDefaultUserWritableDirectory(
        string baseDirectory,
        string subDirectory,
        string? localAppDataRoot,
        Func<string, bool>? isWritable,
        string? dataDirectory = null)
    {
        if ((dataDirectory ?? GetDataDirectory()) is { } data)
        {
            return Path.Combine(data, subDirectory);
        }

        var writable = (isWritable ?? IsDirectoryWritable)(baseDirectory);
        return writable && !string.IsNullOrWhiteSpace(baseDirectory)
            ? Path.Combine(baseDirectory, subDirectory)
            : GetDefaultLocalAppDataSubdirectory(subDirectory, localAppDataRoot);
    }

    /// <summary>
    /// Sprawdza, czy istnieje lokalny plik <c>appsettings.Local.json</c> o wyższym priorytecie niż
    /// <c>%APPDATA%\MusicSync</c> (obok programu lub w katalogu roboczym), żeby GUI (MS-58/MS-59) mogło
    /// wykryć nadpisanie i ostrzec użytkownika przed edycją nieskutecznego pliku.
    /// </summary>
    public static string? FindLocalOverrideSettingsFile(
        string? contentRootDirectory = null,
        string? exeDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(contentRootDirectory))
        {
            var localCandidate = Path.Combine(contentRootDirectory, LocalSettingsFileName);
            if (File.Exists(localCandidate))
            {
                return Path.GetFullPath(localCandidate);
            }
        }

        if (!string.IsNullOrWhiteSpace(exeDirectory))
        {
            var exeCandidate = Path.Combine(exeDirectory, LocalSettingsFileName);
            if (File.Exists(exeCandidate))
            {
                return Path.GetFullPath(exeCandidate);
            }
        }

        return null;
    }

    public static bool IsDirectoryWritable(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return false;
        }

        var probePath = Path.Combine(directory, $".musicsync-write-test-{Guid.NewGuid():N}.tmp");
        try
        {
            using var _ = new FileStream(
                probePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 1,
                FileOptions.DeleteOnClose);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
