using MusicSync.PcTray.Updates;

namespace MusicSync.PcTray.Tests.Updates;

/// <summary>
/// The tray app and MusicSyncServer.iss must agree on the update switches; otherwise a silent update would reset the
/// autostart choice or leave the app closed.
/// </summary>
public sealed class InstallerUpdateContractTests
{
    private static readonly string Iss = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "installer", "MusicSyncServer.iss"))
        .Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public void The_installer_reads_the_update_switch_the_app_passes()
    {
        Assert.Equal("/UPDATE=1", UpdateInstaller.UpdateArgument);
        Assert.Contains("ExpandConstant('{param:UPDATE|0}') = '1'", Iss, StringComparison.Ordinal);
    }

    [Fact]
    public void An_update_keeps_the_autostart_choice_and_does_not_open_the_configuration_window()
    {
        Assert.Contains("if IsUpdateFromApp then\n    Params := Params + ' -SkipAutostart';", Iss, StringComparison.Ordinal);
        Assert.Contains("if IsUpdateFromApp then\n    Launch := '0';", Iss, StringComparison.Ordinal);
    }

    [Fact]
    public void After_an_update_the_installer_starts_the_app_again_as_the_user_with_the_updated_argument()
    {
        var run = Iss.Split('\n').Single(line => line.Contains("Check: IsUpdateFromApp", StringComparison.Ordinal));

        Assert.Contains("Filename: \"{app}\\{#MyAppExeName}\"", run, StringComparison.Ordinal);
        Assert.Contains($"Parameters: \"{Program.UpdatedArgument}\"", run, StringComparison.Ordinal);
        Assert.Contains("runasoriginaluser", run, StringComparison.Ordinal);
        Assert.Contains("nowait", run, StringComparison.Ordinal);
    }

    [Fact]
    public void The_running_app_is_closed_by_the_installer_if_it_is_still_open()
    {
        Assert.Contains("CloseApplications=force", Iss, StringComparison.Ordinal);
        Assert.Contains("CloseApplicationsFilter={#MyAppExeName}", Iss, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MusicSync.slnx")) && !Directory.Exists(Path.Combine(dir.FullName, "installer")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
