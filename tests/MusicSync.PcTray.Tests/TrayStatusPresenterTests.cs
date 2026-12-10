using MusicSync.PcTray.Hosting;

namespace MusicSync.PcTray.Tests;

/// <summary>Ikona, podpis i dymek dla każdego stanu serwera.</summary>
public sealed class TrayStatusPresenterTests : IDisposable
{
    private readonly UiCultureScope _culture = new("pl-PL");

    public void Dispose() => _culture.Dispose();

    [Fact]
    public void Running_is_green_with_port_and_no_balloon()
    {
        var shown = TrayStatusPresenter.Present(new ServerHostStatus(ServerHostState.Running, "ok", ["http://0.0.0.0:5222"]));

        Assert.Equal(TrayIconKind.Running, shown.Icon);
        Assert.Equal("MusicSync Server — działa (port 5222)", shown.Tooltip);
        Assert.Null(shown.BalloonTitle);
        Assert.False(shown.OpenConfiguration);
    }

    [Fact]
    public void Missing_key_warns_and_opens_configuration_right_away()
    {
        var shown = TrayStatusPresenter.Present(new ServerHostStatus(ServerHostState.MissingApiKey, "Brak klucza dostępu."));

        Assert.Equal(TrayIconKind.Warning, shown.Icon);
        Assert.True(shown.OpenConfiguration);
        Assert.NotNull(shown.BalloonTitle);
        Assert.Equal("Brak klucza dostępu.", shown.BalloonText);
    }

    [Fact]
    public void Failure_is_red_and_shows_balloon_with_the_reason()
    {
        var shown = TrayStatusPresenter.Present(new ServerHostStatus(ServerHostState.Failed, "Port serwera jest zajęty."));

        Assert.Equal(TrayIconKind.Error, shown.Icon);
        Assert.Equal("MusicSync Server nie działa", shown.BalloonTitle);
        Assert.Equal("Port serwera jest zajęty.", shown.BalloonText);
        Assert.False(shown.OpenConfiguration);
    }

    [Fact]
    public void Long_error_is_cut_to_the_windows_tooltip_limit()
    {
        var shown = TrayStatusPresenter.Present(new ServerHostStatus(ServerHostState.Failed, new string('x', 400)));

        Assert.Equal(TrayStatusPresenter.MaxTooltipLength, shown.Tooltip.Length);
        Assert.EndsWith("…", shown.Tooltip);
    }

    [Theory]
    [InlineData(ServerHostState.Starting, TrayIconKind.Starting)]
    [InlineData(ServerHostState.Stopped, TrayIconKind.Stopped)]
    public void Starting_and_stopped_are_quiet(ServerHostState state, TrayIconKind icon)
    {
        var shown = TrayStatusPresenter.Present(new ServerHostStatus(state));

        Assert.Equal(icon, shown.Icon);
        Assert.Null(shown.BalloonTitle);
        Assert.False(shown.OpenConfiguration);
    }
}
