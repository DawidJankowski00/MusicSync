namespace MusicSync.PcServer.Services;

/// <summary>
/// Konfiguracja ścieżek i adresów wydań używana przez <see cref="ToolBootstrapper"/>.
/// </summary>
public sealed class ToolBootstrapperOptions
{
    public const string SectionName = "Tools";

    /// <summary>
    /// Katalog, w którym przechowywane są yt-dlp, FFmpeg i spotDL. Gdy nie ustawiono jawnie w konfiguracji,
    /// <see cref="Program.BuildApp"/> wylicza go przez <see cref="Configuration.ServerPaths.ResolveDefaultToolsDirectory"/>
    /// (<c>&lt;exe&gt;\tools</c>, a gdy folder programu nie jest zapisywalny — <c>%LOCALAPPDATA%\MusicSync\tools</c>).
    /// </summary>
    public string ToolsDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "tools");

    public bool SearchPath { get; set; } = true;

    /// <summary>
    /// Opcjonalne nadpisanie katalogów PATH (gdy null, używana jest zmienna środowiskowa PATH).
    /// </summary>
    public IReadOnlyList<string>? PathDirectories { get; set; }

    public string YtDlpDownloadUrl { get; set; } =
        "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";

    public string YtDlpChecksumsUrl { get; set; } =
        "https://github.com/yt-dlp/yt-dlp/releases/latest/download/SHA2-256SUMS";

    public string YtDlpAssetName { get; set; } = "yt-dlp.exe";

    public string FfmpegDownloadUrl { get; set; } =
        "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";

    public string FfmpegChecksumsUrl { get; set; } =
        "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/checksums.sha256";

    public string FfmpegAssetName { get; set; } = "ffmpeg-master-latest-win64-gpl.zip";

    /// <summary>
    /// Czy przy starcie serwera pobrać w tle brakujące narzędzia (yt-dlp, FFmpeg, spotDL) do <see cref="ToolsDirectory"/>.
    /// Testy hostujące serwer ustawiają <c>false</c>, żeby nigdy nie łączyć się z prawdziwym GitHubem.
    /// </summary>
    public bool DownloadMissingOnStartup { get; set; } = true;

    /// <summary>
    /// Whether a missing yt-dlp or FFmpeg is downloaded from <see cref="YtDlpDownloadUrl"/> / <see cref="FfmpegDownloadUrl"/>.
    /// Only on Windows by default, because those downloads are Windows builds. On Linux (home server, container) the
    /// tools come from the system (<c>apt install ffmpeg</c>, <c>pip install spotdl yt-dlp</c>) or the image, and a
    /// missing one is only reported (log and <c>GET /api/health</c>).
    /// </summary>
    public bool DownloadMissingBinaries { get; set; } = OperatingSystem.IsWindows();

    /// <summary>
    /// Czy brakujący spotDL pobierać jako samodzielny plik exe z wydań spotDL (bez Pythona i pip).
    /// Domyślnie tylko na Windows, bo wydania zawierają exe tylko dla tego systemu.
    /// spotDL znaleziony w PATH (instalacja przez pip) dalej jest aktualizowany przez pip.
    /// </summary>
    public bool SpotDlStandaloneDownload { get; set; } = OperatingSystem.IsWindows();

    /// <summary>Adres API GitHub z najnowszym wydaniem spotDL (lista plików wraz z sumą SHA-256 każdego z nich).</summary>
    public string SpotDlLatestReleaseApiUrl { get; set; } =
        "https://api.github.com/repos/spotDL/spotify-downloader/releases/latest";

    /// <summary>Wzorzec nazwy pliku spotDL dla Windows w wydaniu; grupa <c>version</c> to numer wersji.</summary>
    public string SpotDlAssetPattern { get; set; } = @"^spotdl-(?<version>\d+(?:\.\d+){1,3})-win32\.exe$";
}
