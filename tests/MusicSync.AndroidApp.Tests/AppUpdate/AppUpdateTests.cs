using System.Globalization;
using System.Net;
using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp.Tests.AppUpdate;

public sealed class AppVersionTests
{
    [Theory]
    [InlineData("v1.2.3", 1, 2, 3, false)]
    [InlineData("1.2.3", 1, 2, 3, false)]
    [InlineData("1.0", 1, 0, 0, false)]
    [InlineData(" v10.20.30 ", 10, 20, 30, false)]
    [InlineData("v1.1.0-rc1", 1, 1, 0, true)]
    public void Tags_and_display_versions_are_parsed(string text, int major, int minor, int patch, bool prerelease)
    {
        Assert.True(AppVersion.TryParse(text, out var version, out var isPrerelease));
        Assert.Equal(new AppVersion(major, minor, patch), version);
        Assert.Equal(prerelease, isPrerelease);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("v1")]
    [InlineData("v1.2.3.4")]
    [InlineData("1.x.0")]
    public void Malformed_versions_are_rejected(string? text)
    {
        Assert.False(AppVersion.TryParse(text, out _, out _));
    }

    [Theory]
    [InlineData("1.0.10", "1.0.9")]
    [InlineData("1.10.0", "1.9.9")]
    [InlineData("2.0.0", "1.99.99")]
    public void Versions_compare_numerically_not_as_text(string newer, string older)
    {
        AppVersion.TryParse(newer, out var a, out _);
        AppVersion.TryParse(older, out var b, out _);
        Assert.True(a > b);
        Assert.True(b < a);
    }
}

public sealed class GitHubReleasesClientTests
{
    [Fact]
    public async Task Latest_stable_release_with_both_files_is_found_and_request_is_anonymous()
    {
        var release = new FakeRelease();
        var handler = release.CreateHandler();
        var client = new GitHubReleasesClient(new HttpClient(handler), FakeRelease.ApiBase);

        var lookup = await client.GetLatestAsync();

        Assert.Equal(AppUpdateLookupStatus.Found, lookup.Status);
        Assert.Equal(new AppVersion(1, 2, 0), lookup.Release!.Version);
        Assert.Equal(new Uri(FakeRelease.ApkUrl), lookup.Release.Apk.DownloadUrl);
        Assert.Equal(new Uri(FakeRelease.SumsUrl), lookup.Release.Checksums.DownloadUrl);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(FakeRelease.LatestUrl, request.RequestUri!.ToString());
        Assert.Null(request.Headers.Authorization);
        Assert.Equal("MusicSync-Android", request.Headers.UserAgent.ToString());
    }

    [Fact]
    public async Task Default_address_is_the_public_github_api_of_the_project()
    {
        var handler = new FakeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        await new GitHubReleasesClient(new HttpClient(handler)).GetLatestAsync();

        Assert.Equal(
            "https://api.github.com/repos/DawidJankowski00/MusicSync/releases/latest",
            handler.Requests.Single().RequestUri!.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, AppUpdateLookupStatus.RateLimited)]
    [InlineData(HttpStatusCode.TooManyRequests, AppUpdateLookupStatus.RateLimited)]
    [InlineData(HttpStatusCode.NotFound, AppUpdateLookupStatus.NoRelease)]
    [InlineData(HttpStatusCode.InternalServerError, AppUpdateLookupStatus.NetworkError)]
    [InlineData(HttpStatusCode.BadGateway, AppUpdateLookupStatus.NetworkError)]
    public async Task Http_errors_become_statuses_without_exceptions(HttpStatusCode status, AppUpdateLookupStatus expected)
    {
        var release = new FakeRelease { LatestStatus = status };
        var client = new GitHubReleasesClient(new HttpClient(release.CreateHandler()), FakeRelease.ApiBase);

        Assert.Equal(expected, (await client.GetLatestAsync()).Status);
    }

    [Fact]
    public async Task No_network_and_timeout_are_reported_as_network_errors()
    {
        var offline = new GitHubReleasesClient(
            new HttpClient(new FakeHttpHandler(_ => throw new HttpRequestException("Brak sieci"))), FakeRelease.ApiBase);
        var timeout = new GitHubReleasesClient(
            new HttpClient(new FakeHttpHandler(_ => throw new TaskCanceledException("Timeout"))), FakeRelease.ApiBase);

        Assert.Equal(AppUpdateLookupStatus.NetworkError, (await offline.GetLatestAsync()).Status);
        Assert.Equal(AppUpdateLookupStatus.NetworkError, (await timeout.GetLatestAsync()).Status);
    }

    [Fact]
    public async Task Cancellation_by_the_caller_is_not_hidden_as_a_network_error()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var client = new GitHubReleasesClient(new HttpClient(new FakeRelease().CreateHandler()), FakeRelease.ApiBase);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetLatestAsync(cts.Token));
    }

    [Theory]
    [InlineData("v1.3.0-rc1", false)]
    [InlineData("v1.3.0", true)]
    public void Pre_releases_are_skipped_by_tag_suffix_or_flag(string tag, bool flaggedPrerelease)
    {
        var release = new FakeRelease { Tag = tag, Prerelease = flaggedPrerelease };

        Assert.Equal(AppUpdateLookupStatus.NoRelease, GitHubReleasesClient.ParseLatest(release.LatestJson()).Status);
    }

    [Fact]
    public void Draft_is_skipped()
    {
        var json = new FakeRelease().LatestJson().Replace("\"draft\": false", "\"draft\": true", StringComparison.Ordinal);

        Assert.Equal(AppUpdateLookupStatus.NoRelease, GitHubReleasesClient.ParseLatest(json).Status);
    }

    [Theory]
    [InlineData("MusicSync.apk")]
    [InlineData("SHA256SUMS.txt")]
    public void Release_without_apk_or_checksums_is_invalid(string missing)
    {
        var json = new FakeRelease().LatestJson().Replace($"\"{missing}\"", "\"inny-plik\"", StringComparison.Ordinal);

        Assert.Equal(AppUpdateLookupStatus.InvalidRelease, GitHubReleasesClient.ParseLatest(json).Status);
    }

    [Theory]
    [InlineData("nie json")]
    [InlineData("[]")]
    [InlineData("{\"tag_name\": \"najnowsza\", \"assets\": []}")]
    public void Malformed_response_is_invalid_without_exception(string json)
    {
        Assert.Equal(AppUpdateLookupStatus.InvalidRelease, GitHubReleasesClient.ParseLatest(json).Status);
    }
}

public sealed class AppUpdateChecksumsTests
{
    private const string Hash = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

    [Fact]
    public void Sha256sum_text_and_binary_mode_lines_are_read()
    {
        var sums = AppUpdateChecksums.Parse(
            $"{Hash.ToUpperInvariant()}  MusicSync.apk\r\n{new string('1', 64)} *PcServer-win-x64.zip\n");

        Assert.Equal(Hash, sums["MusicSync.apk"]);
        Assert.Equal(new string('1', 64), sums["PcServer-win-x64.zip"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("MusicSync.apk")]
    [InlineData("abc  MusicSync.apk")]
    [InlineData("zz86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08  MusicSync.apk")]
    [InlineData("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08")]
    public void Malformed_lines_are_ignored(string text)
    {
        Assert.False(AppUpdateChecksums.Parse(text).ContainsKey("MusicSync.apk"));
    }
}

public sealed class AppUpdateDownloaderTests
{
    [Fact]
    public async Task Apk_with_matching_size_and_sha256_is_kept_for_installation()
    {
        using var temp = new TempDirectory();
        var release = new FakeRelease();
        var downloader = new AppUpdateDownloader(new HttpClient(release.CreateHandler()), temp.Path);
        var progress = new List<double>();

        var result = await downloader.DownloadAsync(release.ToRelease(), new SyncProgress(progress.Add));

        Assert.Equal(AppUpdateDownloadStatus.Verified, result.Status);
        Assert.Equal(release.Apk, await File.ReadAllBytesAsync(result.ApkPath!));
        Assert.Equal(Path.Combine(temp.Path, "MusicSync-1.2.0.apk"), result.ApkPath);
        Assert.Single(temp.Files);
        Assert.Equal(1.0, progress[^1]);
    }

    [Fact]
    public async Task Apk_with_wrong_checksum_is_deleted()
    {
        using var temp = new TempDirectory();
        var release = new FakeRelease { SumsOverride = $"{new string('a', 64)}  MusicSync.apk\n" };
        var downloader = new AppUpdateDownloader(new HttpClient(release.CreateHandler()), temp.Path);

        var result = await downloader.DownloadAsync(release.ToRelease());

        Assert.Equal(AppUpdateDownloadStatus.ChecksumMismatch, result.Status);
        Assert.Null(result.ApkPath);
        Assert.Empty(temp.Files);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(+1)]
    public async Task Apk_with_wrong_size_is_deleted(int difference)
    {
        using var temp = new TempDirectory();
        var release = new FakeRelease();
        release.DeclaredApkSize = release.Apk.Length + difference;
        var downloader = new AppUpdateDownloader(new HttpClient(release.CreateHandler()), temp.Path);

        var result = await downloader.DownloadAsync(release.ToRelease());

        Assert.Equal(AppUpdateDownloadStatus.SizeMismatch, result.Status);
        Assert.Empty(temp.Files);
    }

    [Fact]
    public async Task Missing_checksum_entry_stops_before_downloading_the_apk()
    {
        using var temp = new TempDirectory();
        var release = new FakeRelease { SumsOverride = $"{new string('1', 64)}  PcServer-win-x64.zip\n" };
        var handler = release.CreateHandler();
        var downloader = new AppUpdateDownloader(new HttpClient(handler), temp.Path);

        var result = await downloader.DownloadAsync(release.ToRelease());

        Assert.Equal(AppUpdateDownloadStatus.MissingChecksum, result.Status);
        Assert.DoesNotContain(handler.Requests, r => r.RequestUri!.ToString() == FakeRelease.ApkUrl);
        Assert.Empty(temp.Files);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.OK)]
    [InlineData(false, HttpStatusCode.ServiceUnavailable)]
    public async Task Network_failure_leaves_no_partial_file(bool apkThrows, HttpStatusCode apkStatus)
    {
        using var temp = new TempDirectory();
        var release = new FakeRelease { ApkThrows = apkThrows, ApkStatus = apkStatus };
        var downloader = new AppUpdateDownloader(new HttpClient(release.CreateHandler()), temp.Path);

        var result = await downloader.DownloadAsync(release.ToRelease());

        Assert.Equal(AppUpdateDownloadStatus.NetworkError, result.Status);
        Assert.Empty(temp.Files);
    }

    [Fact]
    public async Task Connection_lost_in_the_middle_of_the_apk_leaves_no_partial_file()
    {
        using var temp = new TempDirectory();
        var release = new FakeRelease { ApkBreaksAfterBytes = 20_000 };
        var downloader = new AppUpdateDownloader(new HttpClient(release.CreateHandler()), temp.Path);

        var result = await downloader.DownloadAsync(release.ToRelease());

        Assert.Equal(AppUpdateDownloadStatus.NetworkError, result.Status);
        Assert.Empty(temp.Files);
    }

    [Fact]
    public async Task Earlier_downloads_are_removed_before_a_new_one()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Path, "MusicSync-1.1.0.apk"), "stary");
        await File.WriteAllTextAsync(Path.Combine(temp.Path, "MusicSync-1.1.5.apk.part"), "przerwany");
        var release = new FakeRelease();
        var downloader = new AppUpdateDownloader(new HttpClient(release.CreateHandler()), temp.Path);

        await downloader.DownloadAsync(release.ToRelease());

        Assert.Equal([Path.Combine(temp.Path, "MusicSync-1.2.0.apk")], temp.Files);
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}

public sealed class AppUpdateServiceTests
{
    [Theory]
    [InlineData("1.0.0", "v1.2.0", AppUpdateCheckOutcome.Available)]
    [InlineData("1.0", "v1.0.1", AppUpdateCheckOutcome.Available)]
    [InlineData("1.2.0", "v1.2.0", AppUpdateCheckOutcome.UpToDate)]
    [InlineData("1.0", "v1.0.0", AppUpdateCheckOutcome.UpToDate)]
    [InlineData("2.0.0", "v1.9.9", AppUpdateCheckOutcome.UpToDate)]
    [InlineData("nieznana", "v0.0.1", AppUpdateCheckOutcome.Available)]
    public void Only_a_newer_release_is_offered(string installed, string tag, AppUpdateCheckOutcome expected)
    {
        var lookup = GitHubReleasesClient.ParseLatest(new FakeRelease { Tag = tag }.LatestJson());

        var result = AppUpdateService.Decide(installed, lookup);

        Assert.Equal(expected, result.Outcome);
        Assert.Equal(expected == AppUpdateCheckOutcome.Available, result.Release is not null);
    }

    [Theory]
    [InlineData(AppUpdateLookupStatus.NetworkError, AppUpdateCheckOutcome.Unavailable)]
    [InlineData(AppUpdateLookupStatus.RateLimited, AppUpdateCheckOutcome.RateLimited)]
    [InlineData(AppUpdateLookupStatus.NoRelease, AppUpdateCheckOutcome.NoRelease)]
    [InlineData(AppUpdateLookupStatus.InvalidRelease, AppUpdateCheckOutcome.InvalidRelease)]
    public void Lookup_problems_are_shown_as_messages(AppUpdateLookupStatus status, AppUpdateCheckOutcome expected)
    {
        var result = AppUpdateService.Decide("1.0.0", new AppUpdateLookup(status));

        Assert.Equal(expected, result.Outcome);
        Assert.Null(result.Release);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    [Fact]
    public async Task Verified_apk_goes_to_the_system_installer()
    {
        using var harness = new AppUpdateHarness();
        var check = await harness.Service.CheckAsync();

        var result = await harness.Service.DownloadAndInstallAsync(check.Release!);

        Assert.Equal(AppUpdateInstallOutcome.InstallerOpened, result.Outcome);
        Assert.Equal([result.ApkPath!], harness.Installer.Installed);
        Assert.Equal(harness.Release.Apk, await File.ReadAllBytesAsync(result.ApkPath!));
    }

    [Fact]
    public async Task Apk_with_wrong_checksum_never_reaches_the_installer()
    {
        using var harness = new AppUpdateHarness();
        harness.Release.SumsOverride = $"{new string('b', 64)}  MusicSync.apk\n";
        var check = await harness.Service.CheckAsync();

        var result = await harness.Service.DownloadAndInstallAsync(check.Release!);

        Assert.Equal(AppUpdateInstallOutcome.VerificationFailed, result.Outcome);
        Assert.Empty(harness.Installer.Installed);
        Assert.Empty(harness.Directory.Files);
        Assert.Contains("SHA-256", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_install_permission_the_verified_file_is_kept_and_nothing_is_installed()
    {
        using var harness = new AppUpdateHarness();
        harness.Installer.Result = AppInstallStart.PermissionRequired;
        var check = await harness.Service.CheckAsync();

        var result = await harness.Service.DownloadAndInstallAsync(check.Release!);

        Assert.Equal(AppUpdateInstallOutcome.PermissionRequired, result.Outcome);
        Assert.True(File.Exists(result.ApkPath));
        Assert.Contains("Install unknown apps", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Installer_failure_is_a_message_not_a_crash()
    {
        using var harness = new AppUpdateHarness();
        var check = await harness.Service.CheckAsync();
        var throwing = new AppUpdateService(
            new GitHubReleasesClient(new HttpClient(harness.Release.CreateHandler()), FakeRelease.ApiBase),
            new AppUpdateDownloader(new HttpClient(harness.Release.CreateHandler()), harness.Directory.Path),
            new ThrowingInstaller(),
            harness.Store,
            harness.Notifier,
            "1.0.0");

        var result = await throwing.DownloadAndInstallAsync(check.Release!);

        Assert.Equal(AppUpdateInstallOutcome.InstallFailed, result.Outcome);
    }

    private sealed class ThrowingInstaller : IAppUpdateInstaller
    {
        public event Action<AppInstallSessionOutcome>? InstallCompleted { add { } remove { } }

        public AppInstallStart Install(string apkPath) => throw new InvalidOperationException("No installer activity.");
    }
}

public sealed class AppUpdateStartupCheckTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(true, null, true)]
    [InlineData(true, -25.0, true)]
    [InlineData(true, -24.0, true)]
    [InlineData(true, -23.9, false)]
    [InlineData(true, -1.0, false)]
    [InlineData(true, 5.0, true)]
    [InlineData(false, null, false)]
    [InlineData(false, -48.0, false)]
    public void Startup_check_runs_at_most_once_a_day_and_only_when_enabled(bool enabled, double? lastHoursAgo, bool expected)
    {
        var state = new AppUpdateState(enabled, lastHoursAgo is { } hours ? Now.AddHours(hours) : null);

        Assert.Equal(expected, AppUpdateService.ShouldCheckOnStartup(state, Now));
    }

    [Fact]
    public async Task New_version_is_notified_once_and_the_check_is_recorded()
    {
        using var harness = new AppUpdateHarness();

        await harness.Service.CheckOnStartupAsync(Now);
        await harness.Service.CheckOnStartupAsync(Now.AddDays(2));

        Assert.Equal([new AppVersion(1, 2, 0)], harness.Notifier.Notified);
        Assert.Equal(Now.AddDays(2), harness.Store.State.LastCheckUtc);
        Assert.Equal("1.2.0", harness.Store.State.LastNotifiedVersion);
        Assert.Equal(2, harness.RequestsTo(FakeRelease.LatestUrl));
    }

    [Fact]
    public async Task Second_start_on_the_same_day_does_not_ask_github()
    {
        using var harness = new AppUpdateHarness();

        await harness.Service.CheckOnStartupAsync(Now);
        var second = await harness.Service.CheckOnStartupAsync(Now.AddHours(3));

        Assert.Null(second);
        Assert.Equal(1, harness.RequestsTo(FakeRelease.LatestUrl));
    }

    [Fact]
    public async Task Up_to_date_app_is_not_notified()
    {
        using var harness = new AppUpdateHarness(installedVersion: "1.2.0");

        await harness.Service.CheckOnStartupAsync(Now);

        Assert.Empty(harness.Notifier.Notified);
        Assert.Equal(Now, harness.Store.State.LastCheckUtc);
    }

    [Fact]
    public async Task Offline_start_is_not_counted_as_a_check()
    {
        using var harness = new AppUpdateHarness { NetworkFailure = new HttpRequestException("Brak sieci") };

        var result = await harness.Service.CheckOnStartupAsync(Now);

        Assert.Equal(AppUpdateCheckOutcome.Unavailable, result!.Outcome);
        Assert.Null(harness.Store.State.LastCheckUtc);
        Assert.Empty(harness.Notifier.Notified);
    }

    [Fact]
    public async Task Rate_limit_counts_as_a_check_so_the_app_does_not_hammer_github()
    {
        using var harness = new AppUpdateHarness();
        harness.Release.LatestStatus = HttpStatusCode.Forbidden;

        var result = await harness.Service.CheckOnStartupAsync(Now);

        Assert.Equal(AppUpdateCheckOutcome.RateLimited, result!.Outcome);
        Assert.Equal(Now, harness.Store.State.LastCheckUtc);
    }

    [Fact]
    public async Task Disabled_startup_check_never_asks_github()
    {
        using var harness = new AppUpdateHarness();
        harness.Store.State = new AppUpdateState(CheckOnStartup: false);

        Assert.Null(await harness.Service.CheckOnStartupAsync(Now));
        Assert.Empty(harness.Handler.Requests);
    }
}

public sealed class AppUpdateSettingsViewModelTests
{
    [Fact]
    public async Task Check_shows_installed_and_available_versions()
    {
        using var harness = new AppUpdateHarness(installedVersion: "1.0");
        var viewModel = new AppUpdateSettingsViewModel(harness.Service);

        await viewModel.CheckAsync();

        Assert.Equal("Installed version: 1.0.0", viewModel.InstalledVersionText);
        Assert.True(viewModel.IsUpdateAvailable);
        Assert.Equal("Download and install 1.2.0", viewModel.InstallButtonText);
        Assert.Equal("Version 1.2.0 is available.", viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Up_to_date_hides_the_install_button()
    {
        using var harness = new AppUpdateHarness(installedVersion: "1.2.0");
        var viewModel = new AppUpdateSettingsViewModel(harness.Service);

        await viewModel.CheckAsync();

        Assert.False(viewModel.IsUpdateAvailable);
        Assert.Equal("You have the latest version (1.2.0).", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Rate_limit_is_a_message_and_not_an_offer()
    {
        using var harness = new AppUpdateHarness();
        harness.Release.LatestStatus = HttpStatusCode.TooManyRequests;
        var viewModel = new AppUpdateSettingsViewModel(harness.Service);

        await viewModel.CheckAsync();

        Assert.False(viewModel.IsUpdateAvailable);
        Assert.Contains("limiting requests", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_reports_download_progress_and_opens_the_installer()
    {
        using var harness = new AppUpdateHarness();
        var viewModel = new AppUpdateSettingsViewModel(harness.Service);
        var messages = new List<string>();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(viewModel.StatusMessage))
            {
                messages.Add(viewModel.StatusMessage);
            }
        };
        await viewModel.CheckAsync();

        await viewModel.InstallAsync();

        Assert.Contains("Downloading version 1.2.0… 100%", messages);
        Assert.Equal("Confirm the installation of version 1.2.0 in the system window.", viewModel.StatusMessage);
        Assert.Single(harness.Installer.Installed);
    }

    [Fact]
    public async Task After_granting_permission_the_second_press_installs_without_downloading_again()
    {
        using var harness = new AppUpdateHarness();
        harness.Installer.Result = AppInstallStart.PermissionRequired;
        var viewModel = new AppUpdateSettingsViewModel(harness.Service);
        await viewModel.CheckAsync();

        await viewModel.InstallAsync();
        harness.Installer.Result = AppInstallStart.InstallerOpened;
        await viewModel.InstallAsync();

        Assert.Equal(1, harness.RequestsTo(FakeRelease.ApkUrl));
        Assert.Equal(2, harness.Installer.Installed.Count);
        Assert.Equal("Confirm the installation of version 1.2.0 in the system window.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Wrong_checksum_shows_a_message_and_no_installer()
    {
        using var harness = new AppUpdateHarness();
        harness.Release.SumsOverride = $"{new string('c', 64)}  MusicSync.apk\n";
        var viewModel = new AppUpdateSettingsViewModel(harness.Service);
        await viewModel.CheckAsync();

        await viewModel.InstallAsync();

        Assert.Empty(harness.Installer.Installed);
        Assert.Contains("failed the SHA-256 check", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Startup_switch_is_saved()
    {
        using var harness = new AppUpdateHarness();
        var viewModel = new AppUpdateSettingsViewModel(harness.Service);
        viewModel.Load();

        viewModel.CheckOnStartup = false;

        Assert.False(harness.Store.State.CheckOnStartup);
    }

    [Fact]
    public async Task Different_apk_signature_explains_rebuild_mismatch_and_does_not_open_installer()
    {
        using var harness = new AppUpdateHarness();
        harness.SignatureReader.InstalledDigests = ["debug-key-sha256"];
        harness.SignatureReader.ApkDigests = ["release-key-sha256"];
        var viewModel = new AppUpdateSettingsViewModel(harness.Service);
        await viewModel.CheckAsync();

        await viewModel.InstallAsync();

        Assert.Empty(harness.Installer.Installed);
        Assert.Contains("another build", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Uninstall", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("GitHub Releases", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("Music/MusicSync", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AppInstallSessionStatus.Conflict, null, "another build")]
    [InlineData(AppInstallSessionStatus.Aborted, null, "cancelled")]
    [InlineData(AppInstallSessionStatus.Storage, null, "storage")]
    [InlineData(AppInstallSessionStatus.Incompatible, null, "compatible")]
    [InlineData(AppInstallSessionStatus.Invalid, null, "invalid")]
    [InlineData(AppInstallSessionStatus.Blocked, null, "blocked")]
    [InlineData(AppInstallSessionStatus.Failed, "INSTALL_PARSE_FAILED", "INSTALL_PARSE_FAILED")]
    [InlineData(AppInstallSessionStatus.Failed, null, "GitHub Releases")]
    public void Installer_session_outcome_reports_readable_message_in_viewmodel(
        AppInstallSessionStatus status,
        string? detail,
        string expectedSubstring)
    {
        using var harness = new AppUpdateHarness();
        var dispatched = false;
        var viewModel = new AppUpdateSettingsViewModel(
            harness.Service,
            action =>
            {
                dispatched = true;
                action();
            });

        harness.Installer.RaiseInstallCompleted(new AppInstallSessionOutcome(status, detail));

        Assert.True(dispatched);
        Assert.Contains(expectedSubstring, viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Successful_installer_session_does_not_overwrite_status_with_error()
    {
        using var harness = new AppUpdateHarness();
        var viewModel = new AppUpdateSettingsViewModel(harness.Service);

        harness.Installer.RaiseInstallCompleted(new AppInstallSessionOutcome(AppInstallSessionStatus.Success));

        Assert.Equal(string.Empty, viewModel.StatusMessage);
    }
}

public sealed class AppSignatureVerificationTests
{
    [Theory]
    [InlineData(new[] { "AABBCC" }, new[] { "aabbcc" }, ApkSignatureMatch.Matches)]
    [InlineData(new[] { "key-1", "key-2" }, new[] { "KEY-2" }, ApkSignatureMatch.Matches)]
    [InlineData(new[] { "debug-key" }, new[] { "release-key" }, ApkSignatureMatch.Mismatch)]
    [InlineData(new string[0], new[] { "release-key" }, ApkSignatureMatch.Unreadable)]
    [InlineData(new[] { "debug-key" }, new string[0], ApkSignatureMatch.Unreadable)]
    public void Compare_distinguishes_same_different_and_unreadable_signers(
        string[] installed,
        string[] apk,
        ApkSignatureMatch expected)
    {
        Assert.Equal(expected, AppSignatureVerifier.Compare(installed, apk));
    }

    [Fact]
    public void Verify_returns_unreadable_when_signature_reader_throws()
    {
        var reader = new FakeSignatureReader { ThrowOnRead = true };

        Assert.Equal(ApkSignatureMatch.Unreadable, AppSignatureVerifier.Verify(reader, "C:\\temp\\update.apk"));
    }

    [Fact]
    public async Task Matching_signature_opens_installer_and_unreadable_signature_falls_back_to_installer()
    {
        using var harness = new AppUpdateHarness();
        harness.SignatureReader.InstalledDigests = ["same-cert"];
        harness.SignatureReader.ApkDigests = ["SAME-CERT"];
        var matched = await harness.Service.DownloadAndInstallAsync(harness.Release.ToRelease());
        Assert.Equal(AppUpdateInstallOutcome.InstallerOpened, matched.Outcome);

        harness.SignatureReader.ThrowOnRead = true;
        var unreadable = await harness.Service.DownloadAndInstallAsync(harness.Release.ToRelease());
        Assert.Equal(AppUpdateInstallOutcome.InstallerOpened, unreadable.Outcome);
        Assert.Equal(2, harness.Installer.Installed.Count);
    }

    [Fact]
    public async Task Mismatched_signature_returns_polish_and_english_guidance_without_starting_installer()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            using var harness = new AppUpdateHarness();
            harness.SignatureReader.InstalledDigests = ["local-debug"];
            harness.SignatureReader.ApkDigests = ["github-release"];

            CultureInfo.CurrentUICulture = AppCulture.Polish;
            var plResult = await harness.Service.DownloadAndInstallAsync(harness.Release.ToRelease());

            Assert.Equal(AppUpdateInstallOutcome.SignatureMismatch, plResult.Outcome);
            Assert.Contains("innej kompilacji", plResult.Message, StringComparison.Ordinal);
            Assert.Contains("Music/MusicSync", plResult.Message, StringComparison.Ordinal);
            Assert.Empty(harness.Installer.Installed);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
