using MusicSync.PcTray.Updates;

namespace MusicSync.PcTray.Tests.Updates;

/// <summary>Menu and window states for every check result, activity and failure (English; Polish spot checks below).</summary>
public sealed class UpdatePresenterTests
{
    private static readonly ReleaseVersion Running = new(1, 2, 0);

    private static UpdateState After(UpdateCheckStatus status, string? detail = null) =>
        new(Running, LastCheck: new UpdateCheckResult(
            status,
            Running,
            status == UpdateCheckStatus.UpdateAvailable ? ReleaseSamples.Release() : null,
            detail));

    public static TheoryData<UpdateCheckStatus, string, bool> CheckResults => new()
    {
        { UpdateCheckStatus.UpdateAvailable, "Version 1.3.0 is available.", false },
        { UpdateCheckStatus.UpToDate, "You have the latest version.", false },
        { UpdateCheckStatus.DevelopmentBuild, "Development build: updates are not checked.", false },
        { UpdateCheckStatus.NoStableRelease, "No stable release has been published yet.", false },
        { UpdateCheckStatus.NotFound, "No release was found (the repository may not be public yet).", true },
        { UpdateCheckStatus.RateLimited, "GitHub has limited checks for now. Try again later.", true },
        { UpdateCheckStatus.NetworkError, "Could not reach GitHub: No such host is known.", true },
        { UpdateCheckStatus.InvalidRelease, "The latest release is incomplete: No such host is known.", true }
    };

    [Theory]
    [MemberData(nameof(CheckResults))]
    public void Every_check_result_has_a_status_text_and_only_a_newer_release_offers_install(
        UpdateCheckStatus status,
        string expectedText,
        bool isError)
    {
        var presentation = UpdatePresenter.Present(After(status, "No such host is known."));

        Assert.Equal(expectedText, presentation.StatusText);
        Assert.Equal(isError, presentation.IsError);
        Assert.Equal("Version 1.2.0", presentation.VersionText);
        Assert.True(presentation.CanCheck);

        var offered = status == UpdateCheckStatus.UpdateAvailable;
        Assert.Equal(offered, presentation.CanInstall);
        Assert.Equal(offered ? "Update to 1.3.0" : null, presentation.MenuItemText);
        Assert.Equal(offered ? "Install update 1.3.0" : "Install update", presentation.InstallButtonText);
    }

    [Fact]
    public void Every_check_status_is_covered_by_the_table_above()
    {
        var covered = CheckResults.Select(row => (UpdateCheckStatus)row[0]).ToHashSet();
        Assert.Equal(Enum.GetValues<UpdateCheckStatus>().ToHashSet(), covered);
    }

    [Fact]
    public void Before_the_first_check_nothing_is_offered()
    {
        var presentation = UpdatePresenter.Present(new UpdateState(Running));

        Assert.Equal("Not checked yet.", presentation.StatusText);
        Assert.True(presentation.CanCheck);
        Assert.False(presentation.CanInstall);
        Assert.Null(presentation.MenuItemText);
    }

    [Fact]
    public void A_development_build_cannot_check()
    {
        var presentation = UpdatePresenter.Present(new UpdateState(ReleaseVersion.Development));

        Assert.Equal("Development build (0.0.0)", presentation.VersionText);
        Assert.Equal("Development build: updates are not checked.", presentation.StatusText);
        Assert.False(presentation.CanCheck);
    }

    [Theory]
    [InlineData(UpdateActivity.Checking, "Checking for updates…")]
    [InlineData(UpdateActivity.Downloading, "Downloading version 1.3.0…")]
    [InlineData(UpdateActivity.StartingInstaller, "Starting the installer…")]
    public void While_busy_both_buttons_are_disabled_but_the_menu_item_stays(UpdateActivity activity, string expectedText)
    {
        var presentation = UpdatePresenter.Present(After(UpdateCheckStatus.UpdateAvailable) with { Activity = activity });

        Assert.Equal(expectedText, presentation.StatusText);
        Assert.False(presentation.CanCheck);
        Assert.False(presentation.CanInstall);
        Assert.Equal("Update to 1.3.0", presentation.MenuItemText);
    }

    [Theory]
    [InlineData(UpdateDownloadStatus.ChecksumMismatch, "The downloaded installer does not match its checksum and was deleted. Nothing was installed.")]
    [InlineData(UpdateDownloadStatus.SizeMismatch, "The downloaded installer has the wrong size and was deleted. Nothing was installed.")]
    [InlineData(UpdateDownloadStatus.MissingChecksum, "The release has no checksum for the installer. Nothing was installed.")]
    [InlineData(UpdateDownloadStatus.HostNotAllowed, "The download was refused: it does not come from GitHub. Nothing was installed.")]
    [InlineData(UpdateDownloadStatus.NetworkError, "Download failed: timeout")]
    [InlineData(UpdateDownloadStatus.StorageError, "Could not save the installer: timeout")]
    public void A_failed_download_says_why_and_the_install_can_be_retried(UpdateDownloadStatus failure, string expectedText)
    {
        var presentation = UpdatePresenter.Present(After(UpdateCheckStatus.UpdateAvailable) with { DownloadFailure = failure, Detail = "timeout" });

        Assert.Equal(expectedText, presentation.StatusText);
        Assert.True(presentation.IsError);
        Assert.True(presentation.CanInstall);
    }

    [Theory]
    [InlineData(InstallLaunchStatus.Cancelled, "The update was cancelled in the administrator prompt.")]
    [InlineData(InstallLaunchStatus.Failed, "Could not start the installer: unknown error")]
    public void A_failed_installer_start_says_why(InstallLaunchStatus failure, string expectedText)
    {
        var presentation = UpdatePresenter.Present(After(UpdateCheckStatus.UpdateAvailable) with { InstallFailure = failure });

        Assert.Equal(expectedText, presentation.StatusText);
        Assert.True(presentation.IsError);
    }

    [Fact]
    public void Texts_are_polish_on_a_polish_system()
    {
        using var culture = new UiCultureScope("pl-PL");

        var offer = UpdatePresenter.Present(After(UpdateCheckStatus.UpdateAvailable));
        var latest = UpdatePresenter.Present(After(UpdateCheckStatus.UpToDate));

        Assert.Equal("Wersja 1.2.0", offer.VersionText);
        Assert.Equal("Dostępna jest wersja 1.3.0.", offer.StatusText);
        Assert.Equal("Aktualizuj do 1.3.0", offer.MenuItemText);
        Assert.Equal("Zainstaluj aktualizację 1.3.0", offer.InstallButtonText);
        Assert.Equal("Masz najnowszą wersję.", latest.StatusText);
    }
}
