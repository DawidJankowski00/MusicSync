using MusicSync.PcTray.Resources;

namespace MusicSync.PcTray.Hosting;

/// <summary>Tray icon color variant.</summary>
public enum TrayIconKind
{
    Stopped,
    Starting,
    Running,
    Warning,
    Error
}

/// <summary>What to show in the system tray for a given server state.</summary>
/// <param name="Tooltip">Tray icon tooltip text (Windows limits tooltips to 127 characters).</param>
/// <param name="BalloonTitle">Balloon title; null suppresses the balloon notification.</param>
/// <param name="OpenConfiguration">Whether to open Configuration immediately (e.g. missing access key).</param>
public sealed record TrayPresentation(
    TrayIconKind Icon,
    string Tooltip,
    string? BalloonTitle,
    string? BalloonText,
    bool OpenConfiguration);

/// <summary>Maps server state to tray icon, tooltip, and balloon without WinForms dependencies for testing.</summary>
public static class TrayStatusPresenter
{
    public const int MaxTooltipLength = 127;

    public static TrayPresentation Present(ServerHostStatus status)
    {
        var appName = TrayStrings.Get("AppName");
        return status.State switch
        {
            ServerHostState.Running => new TrayPresentation(
                TrayIconKind.Running,
                Tooltip(TrayStrings.Format("TrayStatus_RunningTooltip", appName, FormatPort(status.Addresses))),
                BalloonTitle: null,
                BalloonText: null,
                OpenConfiguration: false),
            ServerHostState.Starting => new TrayPresentation(
                TrayIconKind.Starting,
                Tooltip(TrayStrings.Format("TrayStatus_StartingTooltip", appName)),
                null,
                null,
                false),
            ServerHostState.MissingApiKey => new TrayPresentation(
                TrayIconKind.Warning,
                Tooltip(TrayStrings.Format("TrayStatus_MissingKeyTooltip", appName)),
                TrayStrings.Get("TrayStatus_MissingKeyBalloonTitle"),
                status.Message,
                OpenConfiguration: true),
            ServerHostState.Failed => new TrayPresentation(
                TrayIconKind.Error,
                Tooltip(TrayStrings.Format("TrayStatus_FailedTooltip", appName, status.Message)),
                // Always show startup failure notifications even during silent autostart so users know why the phone cannot connect.
                TrayStrings.Get("TrayStatus_FailedBalloonTitle"),
                status.Message,
                OpenConfiguration: false),
            _ => new TrayPresentation(
                TrayIconKind.Stopped,
                Tooltip(TrayStrings.Format("TrayStatus_StoppedTooltip", appName)),
                null,
                null,
                false)
        };
    }

    /// <summary>Extracts the port from a Kestrel address, e.g. http://0.0.0.0:5222 -> " (port 5222)".</summary>
    private static string FormatPort(IReadOnlyList<string>? addresses)
    {
        var first = addresses?.FirstOrDefault();
        if (first is null)
        {
            return string.Empty;
        }

        var normalized = first.Replace("://+", "://localhost").Replace("://*", "://localhost");
        return Uri.TryCreate(normalized, UriKind.Absolute, out var uri)
            ? TrayStrings.Format("TrayStatus_PortSuffix", uri.Port)
            : string.Empty;
    }

    private static string Tooltip(string text) =>
        text.Length <= MaxTooltipLength ? text : text[..(MaxTooltipLength - 1)] + "…";
}
