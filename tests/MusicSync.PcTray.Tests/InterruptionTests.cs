using System.Net;
using System.Net.NetworkInformation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using MusicSync.PcServer.Configuration;
using MusicSync.PcTray.Hosting;
using MusicSync.PcTray.Tests.Updates;
using MusicSync.PcTray.Updates;
using MusicSync.PcTray.ViewModels;
using MusicSync.Shared;

namespace MusicSync.PcTray.Tests;

/// <summary>Restarts and app updates ask first when they would interrupt music downloads.</summary>
public sealed class InterruptionTests : IDisposable
{
    private const string Key = "SAME-KEY1-SAME-KEY2";

    private readonly TempDirectory _dir = new("musicsync-interruption-");
    private readonly FakeFactory _servers = new();
    private readonly ServerHostController _controller;
    private readonly FakePrompt _prompt = new();
    private readonly InterruptionGuard _guard;
    private readonly ServerSettingsStore _store;

    public InterruptionTests()
    {
        _controller = new ServerHostController(_servers);
        _guard = new InterruptionGuard(() => _controller.ActiveJobCount, _prompt);
        _store = new ServerSettingsStore(_dir.Combine("appsettings.Local.json"));
        _store.Save(new ServerSettings(Key, 5222, new ServerDiscoverySettings(Enabled: true, Port: 5999)));
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Saving_unchanged_settings_or_only_the_autostart_needs_no_restart()
    {
        await _controller.StartAsync();
        using var vm = CreateViewModel();
        vm.Load();

        Assert.Equal(new ConfigurationSaveResult(true, NeedsServerRestart: false), vm.Save());

        vm.AutostartEnabled = true;
        vm.PortText = " 5222 ";
        Assert.Equal(new ConfigurationSaveResult(true, NeedsServerRestart: false), vm.Save());
    }

    [Theory]
    [InlineData("key")]
    [InlineData("port")]
    [InlineData("discovery")]
    public async Task Saving_a_changed_server_setting_needs_a_restart_once(string setting)
    {
        await _controller.StartAsync();
        using var vm = CreateViewModel();
        vm.Load();
        switch (setting)
        {
            case "key": vm.ApiKey = "NEWK-EY11-NEWK-EY22"; break;
            case "port": vm.PortText = "5333"; break;
            default: vm.DiscoveryEnabled = false; break;
        }

        Assert.True(vm.Save().NeedsServerRestart);
        Assert.False(vm.Save().NeedsServerRestart);
    }

    [Fact]
    public void Saving_starts_a_server_that_does_not_run_also_without_a_change()
    {
        using var vm = CreateViewModel();
        vm.Load();

        Assert.True(vm.Save().NeedsServerRestart);
    }

    [Fact]
    public async Task Settings_that_could_not_be_read_always_count_as_changed()
    {
        await _controller.StartAsync();
        File.WriteAllText(_store.FilePath, "{ damaged");
        using var vm = CreateViewModel();
        vm.Load();
        vm.ApiKey = Key;
        // Saving over a damaged file may be refused; a repaired one must restart the server.
        File.Delete(_store.FilePath);

        Assert.True(vm.Save().NeedsServerRestart);
    }

    [Theory]
    [InlineData(InterruptionReason.Restart)]
    [InlineData(InterruptionReason.SettingsSaved)]
    public async Task Without_a_download_the_restart_does_not_ask(InterruptionReason reason)
    {
        await _controller.StartAsync();

        Assert.True(await _guard.RestartAsync(_controller, reason));

        Assert.Empty(_prompt.Questions);
        Assert.Equal(2, _servers.Created);
    }

    [Theory]
    [InlineData(InterruptionReason.Restart, true, 2)]
    [InlineData(InterruptionReason.Restart, false, 1)]
    [InlineData(InterruptionReason.SettingsSaved, true, 2)]
    [InlineData(InterruptionReason.SettingsSaved, false, 1)]
    public async Task With_a_download_the_user_decides_about_the_restart(InterruptionReason reason, bool agree, int expectedServers)
    {
        await _controller.StartAsync();
        _servers.ActiveJobs = 3;
        _prompt.Answer = agree;

        Assert.Equal(agree, await _guard.RestartAsync(_controller, reason));

        Assert.Contains("3", Assert.Single(_prompt.Questions), StringComparison.Ordinal);
        Assert.Equal(expectedServers, _servers.Created);
        Assert.Equal(ServerHostState.Running, _controller.Status.State);
    }

    [Fact]
    public async Task Settings_put_off_by_the_user_are_offered_again_at_the_next_save_until_a_restart()
    {
        await _controller.StartAsync();
        _servers.ActiveJobs = 1;
        _prompt.Answer = false;
        using (var vm = CreateViewModel())
        {
            vm.Load();
            vm.PortText = "5333";
            Assert.True(vm.Save().NeedsServerRestart);
        }

        await _guard.RestartAsync(_controller, InterruptionReason.SettingsSaved);

        using var reopened = CreateViewModel();
        reopened.Load();
        Assert.True(reopened.Save().NeedsServerRestart);

        _servers.ActiveJobs = 0;
        await _guard.RestartAsync(_controller, InterruptionReason.Restart);
        Assert.False(reopened.Save().NeedsServerRestart);
    }

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(2, true, true)]
    [InlineData(2, false, false)]
    public async Task An_update_asks_only_with_a_download_and_a_no_keeps_the_offer(int jobs, bool agree, bool installed)
    {
        await _controller.StartAsync();
        _servers.ActiveJobs = jobs;
        _prompt.Answer = agree;
        var downloader = Downloader();
        var processes = new RecordingProcessStarter();
        var updates = Coordinator(downloader, processes);
        await updates.CheckNowAsync();

        Assert.Equal(installed, await updates.InstallAsync());

        Assert.Equal(jobs > 0 ? 1 : 0, _prompt.Questions.Count);
        Assert.Equal(installed ? 1 : 0, processes.Started.Count);
        Assert.Equal(installed ? 1 : 0, downloader.Calls);
        Assert.NotNull(updates.State.AvailableRelease);
        Assert.Equal(installed ? UpdateActivity.StartingInstaller : UpdateActivity.Idle, updates.State.Activity);
    }

    [Fact]
    public async Task A_download_started_while_the_installer_was_downloading_is_asked_about_too()
    {
        await _controller.StartAsync();
        var downloader = Downloader();
        downloader.Gate = new TaskCompletionSource();
        var processes = new RecordingProcessStarter();
        var updates = Coordinator(downloader, processes);
        await updates.CheckNowAsync();

        var install = updates.InstallAsync();
        _servers.ActiveJobs = 1;
        downloader.Gate.SetResult();

        Assert.False(await install);
        Assert.Single(_prompt.Questions);
        Assert.Empty(processes.Started);
        Assert.Equal(UpdateActivity.Idle, updates.State.Activity);
        Assert.NotNull(updates.State.AvailableRelease);
    }

    [Theory]
    [InlineData("en-US", InterruptionReason.Restart, "Restart now?")]
    [InlineData("pl-PL", InterruptionReason.Restart, "Uruchomić ponownie teraz?")]
    [InlineData("en-US", InterruptionReason.SettingsSaved, "The settings are saved")]
    [InlineData("pl-PL", InterruptionReason.SettingsSaved, "Ustawienia zostały zapisane")]
    [InlineData("en-US", InterruptionReason.Update, "Install the update now?")]
    [InlineData("pl-PL", InterruptionReason.Update, "Zainstalować aktualizację teraz?")]
    public void The_question_is_in_the_app_language(string culture, InterruptionReason reason, string expected)
    {
        using var language = new UiCultureScope(culture);

        new InterruptionGuard(() => 4, _prompt).MayInterrupt(reason);

        var question = Assert.Single(_prompt.Questions);
        Assert.Contains(expected, question, StringComparison.Ordinal);
        Assert.Contains("4", question, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_real_server_reports_its_jobs()
    {
        // A tool that never ends: the job stays running without any network.
        var root = _dir.Combine("server");
        Directory.CreateDirectory(root);
        using var log = new FileLoggerProvider(_dir.Combine("logs"));
        await using var controller = new ServerHostController(new WebServerInstanceFactory(
            log,
            contentRoot: root,
            userConfigDirectory: _dir.Combine("appdata"),
            configure: builder =>
            {
                builder.WebHost.UseUrls("http://127.0.0.1:0");
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Server:ApiKey"] = Key,
                    ["Server:WorkDirectory"] = _dir.Combine("work"),
                    ["Server:Discovery:Enabled"] = "false",
                    ["Tools:SearchPath"] = "false",
                    ["Tools:ToolsDirectory"] = _dir.Combine("tools"),
                    ["Tools:DownloadMissingOnStartup"] = "false",
                    ["Tools:SpotDlStandaloneDownload"] = "false",
                    ["Tools:AutoUpdate:Enabled"] = "false",
                    ["SpotDl:ExecutablePath"] = "powershell.exe",
                    ["SpotDl:PrefixArguments:0"] = "-NoProfile",
                    ["SpotDl:PrefixArguments:1"] = "-Command",
                    ["SpotDl:PrefixArguments:2"] = "Start-Sleep 60 #"
                });
            }));
        await controller.StartAsync();
        Assert.Equal(ServerHostState.Running, controller.Status.State);
        Assert.Equal(0, controller.ActiveJobCount);

        using var http = new HttpClient { BaseAddress = new Uri(controller.Status.Addresses![0]) };
        http.DefaultRequestHeaders.Add("X-Api-Key", Key);
        for (var i = 0; i < 2; i++)
        {
            using var content = System.Net.Http.Json.JsonContent.Create(
                new CreateJobRequest("https://open.spotify.com/album/abc", DownloadEngine.SpotDl, "mp3"), options: MusicSyncJson.Options);
            using var response = await http.PostAsync("/api/jobs", content);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        }

        // One runs, one waits; long enough to see that the first did not fail at once.
        await Task.Delay(700);
        Assert.Equal(2, controller.ActiveJobCount);

        await controller.StopAsync();
        Assert.Equal(0, controller.ActiveJobCount);
    }

    private FakeDownloader Downloader()
    {
        var installer = _dir.Combine("MusicSync-Server-Setup-1.3.0.exe");
        File.WriteAllText(installer, "MZ");
        return new FakeDownloader(new UpdateDownloadResult(UpdateDownloadStatus.Verified, installer));
    }

    private UpdateCoordinator Coordinator(IServerUpdateDownloader downloader, IProcessStarter processes) =>
        new(
            new ServerUpdateChecker(FakeReleaseSource.NewerRelease(), new ReleaseVersion(1, 2, 0)),
            downloader,
            new UpdateInstaller(processes),
            interruptions: _guard);

    private ConfigurationViewModel CreateViewModel() =>
        new(
            _store,
            new AutostartManager(new MemoryRunKeys(), @"C:\Program Files\MusicSync\MusicSyncServer.exe"),
            new ServerHostControllerStatusSource(_controller),
            new OneNetwork(),
            new NoDiagnostics());

    private sealed class FakePrompt : IInterruptionPrompt
    {
        public List<string> Questions { get; } = [];

        public bool Answer { get; set; }

        public bool Ask(string text)
        {
            Questions.Add(text);
            return Answer;
        }
    }

    private sealed class FakeFactory : IServerInstanceFactory
    {
        public int Created { get; private set; }

        public int ActiveJobs { get; set; }

        public IServerInstance Create()
        {
            Created++;
            return new Instance(this);
        }

        private sealed class Instance(FakeFactory owner) : IServerInstance
        {
            public IReadOnlyList<string> Addresses { get; } = ["http://0.0.0.0:5222"];

            public int ActiveJobCount => owner.ActiveJobs;

            public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

            public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class MemoryRunKeys : IRunKeyStore
    {
        private readonly Dictionary<string, string> _values = [];

        public string? GetValue(string name) => _values.GetValueOrDefault(name);

        public void SetValue(string name, string value) => _values[name] = value;

        public void DeleteValue(string name) => _values.Remove(name);
    }

    private sealed class OneNetwork : INetworkInterfaceProvider
    {
        public IReadOnlyList<NetworkInterfaceSnapshot> GetInterfaces() =>
        [
            new("Wi-Fi", "Test Wi-Fi", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, [IPAddress.Parse("192.0.2.44")])
        ];
    }

    private sealed class NoDiagnostics : IServerDiagnosticsClient
    {
        public Task<HealthResponse> GetHealthAsync(Uri baseUri, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<MusicSync.PcServer.Services.ToolUpdateStatus> StartToolUpdateAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<MusicSync.PcServer.Services.ToolUpdateStatus> GetToolUpdateStatusAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
