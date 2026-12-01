namespace MusicSync.PcServer.Services;

/// <summary>
/// Pochodzenie wykrytego narzędzia CLI.
/// </summary>
public enum ToolSource
{
    None,
    LocalTools,
    SystemPath,
    Downloaded
}

/// <summary>
/// Informacja o dostępności pojedynczego narzędzia (yt-dlp, ffmpeg, spotdl).
/// </summary>
public sealed record ToolInfo(
    string Name,
    bool IsAvailable,
    string? ExecutablePath,
    string? Version,
    ToolSource Source,
    string? Message = null);

/// <summary>
/// Zbiorczy raport stanu narzędzi wymaganych przez Silnik 1 (spotDL).
/// </summary>
public sealed record ToolBootstrapReport(
    ToolInfo YtDlp,
    ToolInfo Ffmpeg,
    ToolInfo SpotDl)
{
    public bool IsSpotDlReady => YtDlp.IsAvailable && Ffmpeg.IsAvailable && SpotDl.IsAvailable;
}

/// <summary>
/// Wynik pojedynczej komendy aktualizacji narzędzia.
/// </summary>
public sealed record ToolCommandResult(
    string ToolName,
    bool Succeeded,
    int ExitCode,
    string Output,
    string? ErrorMessage = null);

/// <summary>
/// Zbiorczy wynik aktualizacji narzędzi (yt-dlp oraz spotdl).
/// </summary>
public sealed record ToolUpdateReport(
    ToolCommandResult YtDlp,
    ToolCommandResult SpotDl)
{
    public bool Succeeded => YtDlp.Succeeded && SpotDl.Succeeded;
}

/// <summary>
/// Wyjątek zgłaszany przy niezgodności sumy kontrolnej SHA-256 pobranego archiwum lub pliku binarnego.
/// </summary>
public sealed class ToolChecksumMismatchException(
    string assetName,
    string expectedSha256,
    string actualSha256)
    : InvalidOperationException($"SHA-256 checksum mismatch for '{assetName}': expected {expectedSha256}, actual {actualSha256}.")
{
    public string AssetName { get; } = assetName;
    public string ExpectedSha256 { get; } = expectedSha256;
    public string ActualSha256 { get; } = actualSha256;
}
