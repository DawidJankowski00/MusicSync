using System.Net;
using System.Net.NetworkInformation;
using MusicSync.PcServer.Configuration;
using MusicSync.PcServer.Services;
using MusicSync.PcTray.Hosting;
using MusicSync.PcTray.ViewModels;
using MusicSync.Shared;

namespace MusicSync.PcTray.Tests.Config;

public sealed class ConfigurationViewModelTests : IDisposable
{
    private readonly UiCultureScope _culture = new("pl-PL");
    private readonly TempDirectory _dir = new("musicsync-tray-config-vm-");
    private readonly FakeRunKeyStore _runKeys = new();
    private readonly AutostartManager _autostart;
    private readonly ServerSettingsStore _settingsStore;
    private readonly FakeHostStatusSource _hostStatus = new();
    private readonly FakeNetworkInterfaceProvider _networkInterfaces = new();
    private readonly FakeDiagnosticsClient _diagnostics = new();

    public ConfigurationViewModelTests()
    {
        _autostart = new AutostartManager(_runKeys, @"C:\Program Files\MusicSync\MusicSyncServer.exe");
        _settingsStore = new ServerSettingsStore(_dir.Combine("appsettings.Local.json"));
    }

    public void Dispose()
    {
        _dir.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public void Load_populates_existing_settings_autostart_and_addresses()
    {
        _settingsStore.Save(new ServerSettings("ABCD-1234-EFGH-5678", 5333, new ServerDiscoverySettings(Enabled: false, Port: 5223)));
        _autostart.Enable();
        using var vm = CreateViewModel();

        vm.Load();

        Assert.Equal("ABCD-1234-EFGH-5678", vm.ApiKey);
        Assert.Equal("5333", vm.PortText);
        Assert.False(vm.DiscoveryEnabled);
        Assert.True(vm.AutostartEnabled);
        Assert.True(vm.CanSave);
        Assert.False(vm.ShowKeyChangedWarning);
        Assert.Contains(vm.Addresses, a => a.Url == "http://192.168.1.44:5333");
    }

    [Fact]
    public void Load_prefills_generated_key_when_missing_without_saving_on_cancel()
    {
        using var vm = CreateViewModel(() => "GEN1-GEN2-GEN3-GEN4-GEN5-GEN6");

        vm.Load();

        Assert.Equal("GEN1-GEN2-GEN3-GEN4-GEN5-GEN6", vm.ApiKey);
        Assert.False(vm.ShowKeyChangedWarning);
        Assert.False(File.Exists(_settingsStore.FilePath));
        Assert.False(_autostart.IsEnabled);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("65536")]
    public void Invalid_port_blocks_saving_and_leaves_store_untouched(string invalidPort)
    {
        _settingsStore.Save(new ServerSettings("KEEP-ME11-KEEP-ME22", 5222));
        using var vm = CreateViewModel();
        vm.Load();

        vm.PortText = invalidPort;
        var result = vm.Save();

        Assert.NotNull(vm.PortError);
        Assert.True(vm.HasValidationErrors);
        Assert.False(vm.CanSave);
        Assert.False(result.Saved);
        Assert.False(result.NeedsServerRestart);
        Assert.Equal(5222, _settingsStore.Load().Port);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("5222")]
    [InlineData("65535")]
    public void Valid_boundary_ports_pass_validation(string validPort)
    {
        _settingsStore.Save(new ServerSettings("KEEP-ME11-KEEP-ME22", 5222));
        using var vm = CreateViewModel();
        vm.Load();

        vm.PortText = validPort;

        Assert.Null(vm.PortError);
        Assert.True(vm.CanSave);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ABCD EFGH")]
    public void Invalid_api_key_blocks_saving(string invalidKey)
    {
        _settingsStore.Save(new ServerSettings("KEEP-ME11-KEEP-ME22", 5222));
        using var vm = CreateViewModel();
        vm.Load();

        vm.ApiKey = invalidKey;
        var result = vm.Save();

        Assert.NotNull(vm.ApiKeyError);
        Assert.False(vm.CanSave);
        Assert.False(result.Saved);
        Assert.Equal("KEEP-ME11-KEEP-ME22", _settingsStore.Load().ApiKey);
    }

    [Fact]
    public void GenerateNewKey_sets_draft_and_shows_phone_warning_when_key_already_existed()
    {
        _settingsStore.Save(new ServerSettings("OLDK-EY11-OLDK-EY22", 5222));
        using var vm = CreateViewModel(() => "NEWK-EY11-NEWK-EY22");
        vm.Load();

        vm.GenerateNewKey();

        Assert.Equal("NEWK-EY11-NEWK-EY22", vm.ApiKey);
        Assert.True(vm.ShowKeyChangedWarning);
        Assert.Contains("telefonie", vm.KeyWarningText);
        // Przed kliknięciem Zapisz w pliku dalej jest stary klucz.
        Assert.Equal("OLDK-EY11-OLDK-EY22", _settingsStore.Load().ApiKey);
    }

    [Fact]
    public void Save_persists_settings_and_autostart_and_preserves_discovery_port()
    {
        _settingsStore.Save(new ServerSettings("OLDK-EY11", 5222, new ServerDiscoverySettings(Enabled: true, Port: 5999)));
        using var vm = CreateViewModel();
        vm.Load();

        vm.ApiKey = "NEWK-EY22-NEWK-EY33";
        vm.PortText = "5444";
        vm.DiscoveryEnabled = false;
        vm.AutostartEnabled = true;

        var result = vm.Save();

        Assert.True(result.Saved);
        Assert.True(result.NeedsServerRestart);
        var loaded = _settingsStore.Load();
        Assert.Equal("NEWK-EY22-NEWK-EY33", loaded.ApiKey);
        Assert.Equal(5444, loaded.Port);
        Assert.False(loaded.Discovery.Enabled);
        Assert.Equal(5999, loaded.Discovery.Port);
        Assert.True(_autostart.IsEnabled);
    }

    [Fact]
    public async Task Diagnostics_and_tool_update_reflect_health_and_completion_status()
    {
        _settingsStore.Save(new ServerSettings("KEY1-KEY2-KEY3-KEY4", 5222));
        _hostStatus.Emit(new ServerHostStatus(ServerHostState.Running, "ok", ["http://0.0.0.0:5222"]));
        _diagnostics.Health = new HealthResponse("1.0.0", SpotDlAvailable: true, SpotifyDirectAvailable: false);
        _diagnostics.UpdateStatuses.Enqueue(new ToolUpdateStatus(ToolUpdateState.Running, null, null, null, null, DateTimeOffset.UtcNow, null));
        _diagnostics.UpdateStatuses.Enqueue(new ToolUpdateStatus(ToolUpdateState.Completed, true, null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));

        using var vm = CreateViewModel();
        vm.Load();

        await vm.RefreshDiagnosticsAsync();
        Assert.Equal("gotowy", vm.SpotDlStatusText);
        Assert.Contains("nieskonfigurowany", vm.SpotifyDirectStatusText);

        await vm.UpdateToolsAsync();
        Assert.False(vm.IsUpdatingTools);
        Assert.Contains("zaktualizowane", vm.ToolUpdateStatusText);
        Assert.Equal("KEY1-KEY2-KEY3-KEY4", _diagnostics.LastApiKeyUsed);
    }

    [Fact]
    public async Task Tool_update_says_that_it_waits_for_a_download()
    {
        _settingsStore.Save(new ServerSettings("KEY1-KEY2-KEY3-KEY4", 5222));
        _hostStatus.Emit(new ServerHostStatus(ServerHostState.Running, "ok", ["http://0.0.0.0:5222"]));
        var running = new ToolUpdateStatus(ToolUpdateState.Running, null, null, null, null, DateTimeOffset.UtcNow, null);
        _diagnostics.UpdateStatuses.Enqueue(running with { WaitingForDownload = true });
        _diagnostics.UpdateStatuses.Enqueue(running);
        _diagnostics.UpdateStatuses.Enqueue(running with { State = ToolUpdateState.Completed, Succeeded = true });
        using var vm = CreateViewModel();
        vm.Load();
        var texts = new List<string>();
        vm.StateChanged += () => texts.Add(vm.ToolUpdateStatusText);

        await vm.UpdateToolsAsync();

        var waiting = texts.FindIndex(text => text.Contains("czeka na koniec", StringComparison.Ordinal));
        Assert.True(waiting >= 0);
        Assert.Contains(texts.Skip(waiting + 1), text => text.Contains("aktualizacj", StringComparison.OrdinalIgnoreCase) && !text.Contains("czeka", StringComparison.Ordinal));
        Assert.Contains("zaktualizowane", vm.ToolUpdateStatusText);
    }

    private ConfigurationViewModel CreateViewModel(Func<string>? keyGenerator = null) => new(
        _settingsStore,
        _autostart,
        _hostStatus,
        _networkInterfaces,
        _diagnostics,
        keyGenerator,
        toolUpdatePollInterval: TimeSpan.Zero);

    private sealed class FakeRunKeyStore : IRunKeyStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

        public string? GetValue(string name) => _values.GetValueOrDefault(name);

        public void SetValue(string name, string value) => _values[name] = value;

        public void DeleteValue(string name) => _values.Remove(name);
    }

    private sealed class FakeHostStatusSource : IServerHostStatusSource
    {
        public ServerHostStatus Status { get; private set; } = ServerHostStatus.Stopped;

        public event Action<ServerHostStatus>? StatusChanged;

        public void Emit(ServerHostStatus status)
        {
            Status = status;
            StatusChanged?.Invoke(status);
        }
    }

    private sealed class FakeNetworkInterfaceProvider : INetworkInterfaceProvider
    {
        public IReadOnlyList<NetworkInterfaceSnapshot> GetInterfaces() =>
        [
            new NetworkInterfaceSnapshot(
                "Wi-Fi",
                "Intel Wi-Fi",
                NetworkInterfaceType.Wireless80211,
                OperationalStatus.Up,
                [IPAddress.Parse("192.168.1.44")])
        ];
    }

    private sealed class FakeDiagnosticsClient : IServerDiagnosticsClient
    {
        public HealthResponse Health { get; set; } = new("1.0.0", true, true);

        public Queue<ToolUpdateStatus> UpdateStatuses { get; } = new();

        public string? LastApiKeyUsed { get; private set; }

        public Task<HealthResponse> GetHealthAsync(Uri baseUri, CancellationToken cancellationToken = default) =>
            Task.FromResult(Health);

        public Task<ToolUpdateStatus> StartToolUpdateAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken = default)
        {
            LastApiKeyUsed = apiKey;
            return Task.FromResult(UpdateStatuses.Dequeue());
        }

        public Task<ToolUpdateStatus> GetToolUpdateStatusAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken = default)
        {
            LastApiKeyUsed = apiKey;
            return Task.FromResult(UpdateStatuses.Dequeue());
        }
    }
}
