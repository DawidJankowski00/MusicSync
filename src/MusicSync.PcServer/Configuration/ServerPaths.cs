namespace MusicSync.PcServer.Configuration;

/// <summary>
/// Rozwiązywanie katalogu konfiguracji użytkownika (%APPDATA%\MusicSync) oraz domyślnego folderu roboczego
/// pobrań (%LOCALAPPDATA%\MusicSync\downloads, gdy katalog aplikacji nie jest zapisywalny — np. w Program Files).
/// </summary>
public static class ServerPaths
{
    public const string AppFolderName = "MusicSync";

    public const string ConfigDirectoryEnvVar = "MUSICSYNC_CONFIG_DIR";

    public const string LocalSettingsFileName = "appsettings.Local.json";

    public const int DefaultPort = 5222;

    public const int DefaultDiscoveryPort = 5223;

    public static string GetConfigDirectory(string? overrideDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
        {
            return overrideDirectory;
        }

        var fromEnv = Environment.GetEnvironmentVariable(ConfigDirectoryEnvVar);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return fromEnv;
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            AppFolderName);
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
        Func<string, bool>? isWritable = null) =>
        ResolveDefaultUserWritableDirectory(baseDirectory, "downloads", localAppDataRoot, isWritable);

    /// <summary>
    /// Gdy katalog obok pliku wykonywalnego jest zapisywalny (wersja przenośna / uruchomienie deweloperskie),
    /// domyślny katalog narzędzi (yt-dlp, FFmpeg, spotDL) to <c>&lt;baseDirectory&gt;\tools</c>. W przeciwnym razie
    /// (np. instalacja w Program Files bez praw administratora) zwraca <c>%LOCALAPPDATA%\MusicSync\tools</c>.
    /// </summary>
    public static string ResolveDefaultToolsDirectory(
        string baseDirectory,
        string? localAppDataRoot = null,
        Func<string, bool>? isWritable = null) =>
        ResolveDefaultUserWritableDirectory(baseDirectory, "tools", localAppDataRoot, isWritable);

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
        Func<string, bool>? isWritable)
    {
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
