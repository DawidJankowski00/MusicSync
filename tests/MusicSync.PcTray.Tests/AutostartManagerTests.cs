using MusicSync.PcTray.Hosting;

namespace MusicSync.PcTray.Tests;

/// <summary>Autostart na atrapie klucza Run — prawdziwy rejestr nie jest ruszany.</summary>
public sealed class AutostartManagerTests
{
    private const string ExePath = @"C:\Program Files\MusicSync\MusicSyncServer.exe";

    [Fact]
    public void Enable_writes_quoted_executable_path_with_autostart_argument_to_run_key()
    {
        var store = new FakeRunKeyStore();
        var manager = new AutostartManager(store, ExePath);

        manager.Enable();

        Assert.Equal("\"C:\\Program Files\\MusicSync\\MusicSyncServer.exe\" --autostart", store.Values["MusicSyncServer"]);
        Assert.True(manager.IsEnabled);
    }

    [Fact]
    public void Disable_removes_the_run_key_value()
    {
        var store = new FakeRunKeyStore();
        var manager = new AutostartManager(store, ExePath);
        manager.Enable();

        manager.Disable();

        Assert.False(store.Values.ContainsKey("MusicSyncServer"));
        Assert.False(manager.IsEnabled);
    }

    [Fact]
    public void Entry_pointing_to_an_old_install_location_counts_as_disabled_and_enable_fixes_it()
    {
        var store = new FakeRunKeyStore();
        store.Values["MusicSyncServer"] = "\"D:\\Stary\\MusicSyncServer.exe\" --autostart";
        var manager = new AutostartManager(store, ExePath);

        Assert.False(manager.IsEnabled);

        manager.Set(true);

        Assert.True(manager.IsEnabled);
        Assert.Equal(manager.Command, store.Values["MusicSyncServer"]);
    }

    [Fact]
    public void Other_programs_in_run_key_are_left_untouched()
    {
        var store = new FakeRunKeyStore();
        store.Values["OneDrive"] = "\"C:\\OneDrive.exe\" /background";
        var manager = new AutostartManager(store, ExePath);

        manager.Enable();
        manager.Disable();

        Assert.Equal("\"C:\\OneDrive.exe\" /background", store.Values["OneDrive"]);
        Assert.Single(store.Values);
    }

    [Fact]
    public void Disable_when_not_enabled_does_nothing_and_does_not_throw()
    {
        var store = new FakeRunKeyStore();
        var manager = new AutostartManager(store, ExePath);

        manager.Disable();

        Assert.Empty(store.Values);
        Assert.False(manager.IsEnabled);
    }

    private sealed class FakeRunKeyStore : IRunKeyStore
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? GetValue(string name) => Values.GetValueOrDefault(name);

        public void SetValue(string name, string value) => Values[name] = value;

        public void DeleteValue(string name) => Values.Remove(name);
    }
}
