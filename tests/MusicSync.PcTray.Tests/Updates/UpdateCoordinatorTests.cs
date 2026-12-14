using MusicSync.PcServer.Configuration;
using MusicSync.PcTray.Updates;

namespace MusicSync.PcTray.Tests.Updates;

public sealed class UpdateCoordinatorTests : IDisposable
{
    private static readonly ReleaseVersion Running = new(1, 2, 0);

    private readonly TempDirectory _dir = new("musicsync-update-coordinator-");
    private readonly RecordingProcessStarter _processes = new();

    public void Dispose() => _dir.Dispose();

    private string InstallerFile()
    {
        var path = _dir.Combine("MusicSync-Server-Setup-1.3.0.exe");
        File.WriteAllText(path, "MZ");
        return path;
    }

    private UpdateCoordinator Create(
        IServerReleaseSource? source = null,
        IServerUpdateDownloader? downloader = null,
        ServerSettingsStore? store = null) =>
        new(
            new ServerUpdateChecker(source ?? FakeReleaseSource.NewerRelease(), Running),
            downloader ?? new FakeDownloader(new UpdateDownloadResult(UpdateDownloadStatus.Verified, InstallerFile())),
            new UpdateInstaller(_processes),
            store);

    [Fact]
    public async Task Check_now_shows_the_newer_release_and_announces_it_once()
    {
        var coordinator = Create();
        var found = new List<ReleaseVersion>();
        var activities = new List<UpdateActivity>();
        coordinator.UpdateFound += r => found.Add(r.Version);
        coordinator.StateChanged += s => activities.Add(s.Activity);

        await coordinator.CheckNowAsync();
        await coordinator.CheckNowAsync();
        coordinator.ReportCheck(new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, Running, ReleaseSamples.Release()));

        Assert.Equal(new ReleaseVersion(1, 3, 0), coordinator.State.AvailableRelease!.Version);
        Assert.Equal([new ReleaseVersion(1, 3, 0)], found);
        Assert.Equal([UpdateActivity.Checking, UpdateActivity.Idle, UpdateActivity.Checking, UpdateActivity.Idle, UpdateActivity.Idle], activities);
    }

    [Fact]
    public async Task Install_downloads_starts_the_silent_installer_and_asks_the_app_to_close()
    {
        var coordinator = Create();
        var closeRequests = 0;
        coordinator.InstallerStarted += () => closeRequests++;
        await coordinator.CheckNowAsync();

        var started = await coordinator.InstallAsync();

        Assert.True(started);
        Assert.Equal(1, closeRequests);
        var start = Assert.Single(_processes.Started);
        Assert.Equal(InstallerFile(), start.FileName);
        Assert.StartsWith("/SILENT /SUPPRESSMSGBOXES /NORESTART /UPDATE=1", start.Arguments, StringComparison.Ordinal);
        Assert.Equal(UpdateActivity.StartingInstaller, coordinator.State.Activity);
    }

    [Theory]
    [InlineData(UpdateDownloadStatus.ChecksumMismatch)]
    [InlineData(UpdateDownloadStatus.SizeMismatch)]
    [InlineData(UpdateDownloadStatus.MissingChecksum)]
    [InlineData(UpdateDownloadStatus.HostNotAllowed)]
    [InlineData(UpdateDownloadStatus.NetworkError)]
    [InlineData(UpdateDownloadStatus.StorageError)]
    public async Task A_download_that_is_not_verified_never_starts_anything(UpdateDownloadStatus failure)
    {
        var coordinator = Create(downloader: new FakeDownloader(new UpdateDownloadResult(failure, Detail: "why")));
        var closeRequests = 0;
        coordinator.InstallerStarted += () => closeRequests++;
        await coordinator.CheckNowAsync();

        var started = await coordinator.InstallAsync();

        Assert.False(started);
        Assert.Empty(_processes.Started);
        Assert.Equal(0, closeRequests);
        Assert.Equal(UpdateActivity.Idle, coordinator.State.Activity);
        Assert.Equal(failure, coordinator.State.DownloadFailure);
        // The offer stays, so the user can try again.
        Assert.NotNull(coordinator.State.AvailableRelease);
    }

    [Fact]
    public async Task A_declined_administrator_prompt_keeps_the_app_running()
    {
        _processes.Throw = new System.ComponentModel.Win32Exception(1223);
        var coordinator = Create();
        var closeRequests = 0;
        coordinator.InstallerStarted += () => closeRequests++;
        await coordinator.CheckNowAsync();

        Assert.False(await coordinator.InstallAsync());

        Assert.Equal(0, closeRequests);
        Assert.Equal(InstallLaunchStatus.Cancelled, coordinator.State.InstallFailure);
    }

    [Fact]
    public async Task Nothing_is_installed_without_a_newer_release()
    {
        var downloader = new FakeDownloader(new UpdateDownloadResult(UpdateDownloadStatus.Verified, InstallerFile()));
        var coordinator = Create(source: new FakeReleaseSource(new ReleaseLookup(ReleaseLookupStatus.NotFound)), downloader: downloader);
        await coordinator.CheckNowAsync();

        Assert.False(await coordinator.InstallAsync());

        Assert.Equal(0, downloader.Calls);
        Assert.Empty(_processes.Started);
    }

    [Fact]
    public async Task A_daily_check_does_not_interrupt_a_download_and_a_second_install_is_ignored()
    {
        var downloader = new FakeDownloader(new UpdateDownloadResult(UpdateDownloadStatus.Verified, InstallerFile()))
        {
            Gate = new TaskCompletionSource()
        };
        var coordinator = Create(downloader: downloader);
        await coordinator.CheckNowAsync();

        var install = coordinator.InstallAsync();
        coordinator.ReportCheck(new UpdateCheckResult(UpdateCheckStatus.NetworkError, Running, Detail: "offline"));
        var second = await coordinator.InstallAsync();
        Assert.Equal(UpdateActivity.Downloading, coordinator.State.Activity);
        downloader.Gate.SetResult();

        Assert.True(await install);
        Assert.False(second);
        Assert.Equal(1, downloader.Calls);
    }

    [Fact]
    public void The_automatic_check_setting_is_read_and_saved_in_the_settings_file()
    {
        var store = new ServerSettingsStore(_dir.Combine("appsettings.Local.json"));
        var coordinator = Create(store: store);

        Assert.True(coordinator.AutoCheckEnabled);
        Assert.Null(coordinator.SetAutoCheck(false));

        Assert.False(coordinator.AutoCheckEnabled);
        Assert.False(store.LoadUpdateSettings().AutoCheck);
    }
}
