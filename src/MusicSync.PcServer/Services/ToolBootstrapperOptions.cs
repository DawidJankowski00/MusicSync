namespace MusicSync.PcServer.Services;

/// <summary>
/// Konfiguracja ścieżek i adresów wydań używana przez <see cref="ToolBootstrapper"/>.
/// </summary>
public sealed class ToolBootstrapperOptions
{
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
}
