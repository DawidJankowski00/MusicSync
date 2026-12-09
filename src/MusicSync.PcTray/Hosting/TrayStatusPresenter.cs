using MusicSync.PcTray.Resources;

namespace MusicSync.PcTray.Hosting;

/// <summary>Kolor ikony w zasobniku.</summary>
public enum TrayIconKind
{
    Stopped,
    Starting,
    Running,
    Warning,
    Error
}

/// <summary>Co pokazać w zasobniku dla danego stanu serwera.</summary>
/// <param name="Tooltip">Podpis ikony (Windows przyjmuje najwyżej 127 znaków).</param>
/// <param name="BalloonTitle">Tytuł dymka; null = bez dymka.</param>
/// <param name="OpenConfiguration">Czy od razu otworzyć Konfigurację (np. brak klucza).</param>
public sealed record TrayPresentation(
    TrayIconKind Icon,
    string Tooltip,
    string? BalloonTitle,
    string? BalloonText,
    bool OpenConfiguration);

/// <summary>Zamiana stanu serwera na ikonę, podpis i dymek — bez WinForms, żeby dało się to testować.</summary>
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
                // Błąd zawsze pokazujemy, także po cichym starcie z Windows: inaczej telefon „nie widzi” serwera bez powodu.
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

    /// <summary>Port z adresu Kestrel, np. http://0.0.0.0:5222 → „ (port 5222)”.</summary>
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
