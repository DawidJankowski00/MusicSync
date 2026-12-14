using System.Net;
using System.Net.NetworkInformation;
using MusicSync.PcServer.Configuration;
using MusicSync.PcServer.Services;
using MusicSync.PcTray.Forms;
using MusicSync.PcTray.Hosting;
using MusicSync.PcTray.Updates;
using MusicSync.PcTray.ViewModels;
using MusicSync.Shared;

namespace MusicSync.PcTray.Tests.Updates;

/// <summary>The "Updates" section of the real configuration window, driven by a coordinator with fakes.</summary>
public sealed class ConfigurationFormUpdateTests : IDisposable
{
    private readonly TempDirectory _dir = new("musicsync-form-update-");

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void The_window_shows_the_version_checks_on_click_and_offers_the_install()
    {
        RunOnSta(() =>
        {
            var store = ServerSettingsStore.CreateDefault(_dir.Combine("appdata"));
            store.Save(new ServerSettings("ABCD-1234-EFGH-5678", 5222));
            var coordinator = Coordinator(store, FakeReleaseSource.NewerRelease());
            using var vm = ViewModel(store);
            using var form = new ConfigurationForm(vm, coordinator);

            Assert.Equal("Version 1.2.0", form.UpdateVersionText);
            Assert.Equal("Not checked yet.", form.UpdateStatusText);
            Assert.True(form.CanCheckForUpdates);
            Assert.False(form.CanInstallUpdate);
            Assert.True(form.UpdateAutoCheckChecked);

            form.ClickCheckForUpdatesAsync().GetAwaiter().GetResult();
            Application.DoEvents();

            Assert.Equal("Version 1.3.0 is available.", form.UpdateStatusText);
            Assert.True(form.CanInstallUpdate);
            Assert.Equal("Install update 1.3.0", form.InstallUpdateText);
        });
    }

    [Fact]
    public void A_failed_check_is_shown_and_nothing_is_offered()
    {
        RunOnSta(() =>
        {
            var store = ServerSettingsStore.CreateDefault(_dir.Combine("appdata"));
            store.Save(new ServerSettings("ABCD-1234-EFGH-5678", 5222));
            var coordinator = Coordinator(store, new FakeReleaseSource(new ReleaseLookup(ReleaseLookupStatus.RateLimited)));
            using var vm = ViewModel(store);
            using var form = new ConfigurationForm(vm, coordinator);

            form.ClickCheckForUpdatesAsync().GetAwaiter().GetResult();
            Application.DoEvents();

            Assert.Equal("GitHub has limited checks for now. Try again later.", form.UpdateStatusText);
            Assert.False(form.CanInstallUpdate);
            Assert.True(form.CanCheckForUpdates);
        });
    }

    [Fact]
    public void Turning_automatic_checks_off_is_saved_at_once_and_survives_saving_the_window()
    {
        RunOnSta(() =>
        {
            var store = ServerSettingsStore.CreateDefault(_dir.Combine("appdata"));
            store.Save(new ServerSettings("ABCD-1234-EFGH-5678", 5222));
            var coordinator = Coordinator(store, FakeReleaseSource.NewerRelease());
            using var vm = ViewModel(store);
            using var form = new ConfigurationForm(vm, coordinator);

            form.SetUpdateAutoCheck(false);
            Assert.False(store.LoadUpdateSettings().AutoCheck);

            vm.PortText = "5333";
            Assert.True(vm.Save().Saved);

            Assert.False(store.LoadUpdateSettings().AutoCheck);
            Assert.Equal(5333, store.Load().Port);
        });
    }

    private UpdateCoordinator Coordinator(ServerSettingsStore store, IServerReleaseSource source)
    {
        var installer = _dir.Combine("MusicSync-Server-Setup-1.3.0.exe");
        File.WriteAllText(installer, "MZ");
        return new UpdateCoordinator(
            new ServerUpdateChecker(source, new ReleaseVersion(1, 2, 0)),
            new FakeDownloader(new UpdateDownloadResult(UpdateDownloadStatus.Verified, installer)),
            new UpdateInstaller(new RecordingProcessStarter()),
            store);
    }

    private static ConfigurationViewModel ViewModel(ServerSettingsStore store) =>
        new(
            store,
            new AutostartManager(new NoRunKeys(), @"C:\Program Files\MusicSync\MusicSyncServer.exe"),
            new StoppedHost(),
            new OneNetwork(),
            new HealthyDiagnostics());

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private sealed class NoRunKeys : IRunKeyStore
    {
        public string? GetValue(string name) => null;
        public void SetValue(string name, string value) { }
        public void DeleteValue(string name) { }
    }

    private sealed class StoppedHost : IServerHostStatusSource
    {
        public ServerHostStatus Status => ServerHostStatus.Stopped;
        public event Action<ServerHostStatus>? StatusChanged { add { } remove { } }
    }

    private sealed class OneNetwork : INetworkInterfaceProvider
    {
        public IReadOnlyList<NetworkInterfaceSnapshot> GetInterfaces() =>
        [
            new NetworkInterfaceSnapshot("Wi-Fi", "Test Wi-Fi", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, [IPAddress.Parse("192.0.2.44")])
        ];
    }

    private sealed class HealthyDiagnostics : IServerDiagnosticsClient
    {
        public Task<HealthResponse> GetHealthAsync(Uri baseUri, CancellationToken cancellationToken = default) =>
            Task.FromResult(new HealthResponse("1.0.0", true, true));

        public Task<ToolUpdateStatus> StartToolUpdateAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ToolUpdateStatus> GetToolUpdateStatusAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
