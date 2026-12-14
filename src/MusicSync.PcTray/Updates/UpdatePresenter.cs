using MusicSync.PcTray.Resources;

namespace MusicSync.PcTray.Updates;

/// <summary>Texts and enabled states for the update controls of the tray menu and the configuration window.</summary>
/// <param name="MenuItemText">"Update to X.Y.Z" in the tray menu; null hides the item.</param>
public sealed record UpdatePresentation(
    string VersionText,
    string StatusText,
    bool IsError,
    bool CanCheck,
    bool CanInstall,
    string InstallButtonText,
    string? MenuItemText);

/// <summary>Maps <see cref="UpdateState"/> to <see cref="UpdatePresentation"/> (no WinForms, so it is unit tested).</summary>
public static class UpdatePresenter
{
    public static UpdatePresentation Present(UpdateState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var development = state.Current.IsDevelopment;
        var versionText = development
            ? TrayStrings.Get("Update_VersionDevelopment")
            : TrayStrings.Format("Update_Version", state.Current);
        var release = state.AvailableRelease;
        var idle = state.Activity == UpdateActivity.Idle;
        var (status, isError) = StatusOf(state);

        return new UpdatePresentation(
            versionText,
            status,
            isError,
            CanCheck: idle && !development,
            CanInstall: idle && release is not null,
            InstallButtonText: release is null
                ? TrayStrings.Get("Update_InstallButton")
                : TrayStrings.Format("Update_InstallButtonVersion", release.Version),
            MenuItemText: release is null ? null : TrayStrings.Format("TrayMenu_UpdateTo", release.Version));
    }

    private static (string Text, bool IsError) StatusOf(UpdateState state)
    {
        var detail = string.IsNullOrWhiteSpace(state.Detail) ? TrayStrings.Get("Update_UnknownError") : state.Detail;

        switch (state.Activity)
        {
            case UpdateActivity.Checking:
                return (TrayStrings.Get("Update_Checking"), false);
            case UpdateActivity.Downloading:
                return (TrayStrings.Format("Update_Downloading", state.AvailableRelease?.Version.ToString() ?? string.Empty), false);
            case UpdateActivity.StartingInstaller:
                return (TrayStrings.Get("Update_StartingInstaller"), false);
        }

        if (state.DownloadFailure is { } download)
        {
            return (download switch
            {
                UpdateDownloadStatus.HostNotAllowed => TrayStrings.Get("Update_DownloadHostNotAllowed"),
                UpdateDownloadStatus.MissingChecksum => TrayStrings.Get("Update_DownloadMissingChecksum"),
                UpdateDownloadStatus.SizeMismatch => TrayStrings.Get("Update_DownloadSizeMismatch"),
                UpdateDownloadStatus.ChecksumMismatch => TrayStrings.Get("Update_DownloadChecksumMismatch"),
                UpdateDownloadStatus.StorageError => TrayStrings.Format("Update_DownloadStorageError", detail),
                _ => TrayStrings.Format("Update_DownloadNetworkError", detail)
            }, true);
        }

        if (state.InstallFailure is { } install)
        {
            return install == InstallLaunchStatus.Cancelled
                ? (TrayStrings.Get("Update_InstallCancelled"), true)
                : (TrayStrings.Format("Update_InstallFailed", detail), true);
        }

        var check = state.LastCheck;
        if (check is null)
        {
            return state.Current.IsDevelopment
                ? (TrayStrings.Get("Update_DevelopmentBuild"), false)
                : (TrayStrings.Get("Update_NotChecked"), false);
        }

        var checkDetail = string.IsNullOrWhiteSpace(check.Detail) ? TrayStrings.Get("Update_UnknownError") : check.Detail;
        return check.Status switch
        {
            UpdateCheckStatus.UpdateAvailable when check.Release is not null =>
                (TrayStrings.Format("Update_Available", check.Release.Version), false),
            UpdateCheckStatus.UpdateAvailable or UpdateCheckStatus.UpToDate =>
                (TrayStrings.Get("Update_UpToDate"), false),
            UpdateCheckStatus.DevelopmentBuild => (TrayStrings.Get("Update_DevelopmentBuild"), false),
            UpdateCheckStatus.NoStableRelease => (TrayStrings.Get("Update_NoStableRelease"), false),
            UpdateCheckStatus.NotFound => (TrayStrings.Get("Update_NotFound"), true),
            UpdateCheckStatus.RateLimited => (TrayStrings.Get("Update_RateLimited"), true),
            UpdateCheckStatus.InvalidRelease => (TrayStrings.Format("Update_InvalidRelease", checkDetail), true),
            _ => (TrayStrings.Format("Update_NetworkError", checkDetail), true)
        };
    }
}
