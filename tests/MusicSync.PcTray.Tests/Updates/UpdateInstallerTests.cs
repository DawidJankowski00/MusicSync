using System.ComponentModel;
using MusicSync.PcTray.Updates;

namespace MusicSync.PcTray.Tests.Updates;

public sealed class UpdateInstallerTests : IDisposable
{
    private readonly TempDirectory _dir = new("musicsync-update-install-");

    public void Dispose() => _dir.Dispose();

    private string FakeInstaller()
    {
        var path = _dir.Combine("MusicSync-Server-Setup-1.3.0.exe");
        File.WriteAllText(path, "MZ");
        return path;
    }

    [Fact]
    public void The_installer_runs_silently_as_an_update_with_administrator_rights()
    {
        var starter = new RecordingProcessStarter();
        var installer = FakeInstaller();
        var log = _dir.Combine("logs folder", "update-setup.log");

        var result = new UpdateInstaller(starter, log).Launch(installer);

        Assert.Equal(InstallLaunchStatus.Started, result.Status);
        var start = Assert.Single(starter.Started);
        Assert.Equal(installer, start.FileName);
        Assert.Equal($"/SILENT /SUPPRESSMSGBOXES /NORESTART /UPDATE=1 \"/LOG={log}\"", start.Arguments);
        // Shell execution lets Windows show the administrator prompt the installer requires.
        Assert.True(start.UseShellExecute);
        Assert.Equal(_dir.Path, start.WorkingDirectory);
    }

    [Fact]
    public void Without_a_log_file_no_log_switch_is_passed()
    {
        Assert.Equal(
            "/SILENT /SUPPRESSMSGBOXES /NORESTART /UPDATE=1",
            UpdateInstaller.CreateStartInfo(FakeInstaller()).Arguments);
    }

    [Fact]
    public void Declining_the_administrator_prompt_is_a_cancel_not_a_crash()
    {
        var starter = new RecordingProcessStarter { Throw = new Win32Exception(1223) };

        var result = new UpdateInstaller(starter).Launch(FakeInstaller());

        Assert.Equal(InstallLaunchStatus.Cancelled, result.Status);
    }

    [Fact]
    public void A_start_failure_is_reported()
    {
        var starter = new RecordingProcessStarter { Throw = new Win32Exception(2, "The system cannot find the file specified.") };

        var result = new UpdateInstaller(starter).Launch(FakeInstaller());

        Assert.Equal(InstallLaunchStatus.Failed, result.Status);
        Assert.Contains("cannot find", result.Detail);
    }

    [Fact]
    public void A_missing_installer_file_is_never_started()
    {
        var starter = new RecordingProcessStarter();

        var result = new UpdateInstaller(starter).Launch(_dir.Combine("missing.exe"));

        Assert.Equal(InstallLaunchStatus.Failed, result.Status);
        Assert.Empty(starter.Started);
    }
}
