using MusicSync.AndroidApp.Services.Player;
using MusicSync.AndroidApp.Tests.Localization;
using MusicSync.AndroidApp.Tests.Player.ViewModels;
using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Tests.Player;

public sealed class AudioOutputTests
{
    private static readonly AudioOutputDevice Speaker = new(1, "Speaker", AudioOutputKind.Speaker);
    private static readonly AudioOutputDevice Wired = new(2, "Wired headphones", AudioOutputKind.Wired);
    private static readonly AudioOutputDevice BtHeadphones = new(3, "Sony WH-1000XM5", AudioOutputKind.Bluetooth);
    private static readonly AudioOutputDevice UsbDac = new(4, "FiiO KA11", AudioOutputKind.Usb);

    [Fact]
    public void Default_output_prefers_external_devices_over_speaker_and_falls_back_when_empty()
    {
        var platform = new FakeAudioOutputPlatform();
        using var controller = new AudioOutputController(platform);

        Assert.Equal(AudioOutputState.DefaultSpeaker, controller.State.CurrentDevice);
        Assert.False(controller.State.IsExternalOutput);

        platform.SetDevices([Speaker, Wired, BtHeadphones, UsbDac]);
        Assert.Equal(BtHeadphones, controller.State.CurrentDevice);
        Assert.True(controller.State.IsExternalOutput);
        Assert.Equal([BtHeadphones, UsbDac, Wired, Speaker], controller.State.Devices);

        platform.SetDevices([Speaker, Wired]);
        Assert.Equal(Wired, controller.State.CurrentDevice);
        Assert.True(controller.State.IsExternalOutput);

        platform.SetDevices([Speaker]);
        Assert.Equal(Speaker, controller.State.CurrentDevice);
        Assert.False(controller.State.IsExternalOutput);
    }

    [Fact]
    public async Task Selecting_speaker_while_headphones_connected_sets_preferred_device_and_clears_accent()
    {
        var platform = new FakeAudioOutputPlatform([Speaker, Wired]);
        using var controller = new AudioOutputController(platform);
        var states = new List<AudioOutputState>();
        controller.StateChanged += (_, state) => states.Add(state);

        Assert.True(controller.State.IsExternalOutput);

        var ok = await controller.SelectDeviceAsync(Speaker.Id);
        Assert.True(ok);
        Assert.Equal([Speaker.Id], platform.PreferredDeviceHistory);
        Assert.Equal(Speaker, controller.State.CurrentDevice);
        Assert.Equal(Speaker.Id, controller.State.PreferredDeviceId);
        Assert.True(controller.State.HasPreferredDevice);
        Assert.False(controller.State.IsExternalOutput);
        Assert.Single(states);

        await controller.ResetToDefaultAsync();
        Assert.Equal([Speaker.Id, null], platform.PreferredDeviceHistory);
        Assert.Null(controller.State.PreferredDeviceId);
        Assert.False(controller.State.HasPreferredDevice);
        Assert.Equal(Wired, controller.State.CurrentDevice);
        Assert.True(controller.State.IsExternalOutput);
    }

    [Fact]
    public async Task Disappearance_of_selected_preferred_device_resets_preference_and_falls_back_to_default()
    {
        var platform = new FakeAudioOutputPlatform([Speaker, BtHeadphones]);
        using var controller = new AudioOutputController(platform);

        Assert.True(await controller.SelectDeviceAsync(BtHeadphones.Id));
        Assert.Equal(BtHeadphones.Id, controller.State.PreferredDeviceId);
        Assert.Equal(BtHeadphones, controller.State.CurrentDevice);

        // Odłączenie słuchawek Bluetooth w trakcie odtwarzania: preferencja musi zniknąć i wyczyścić się na platformie.
        platform.SetDevices([Speaker]);

        Assert.Null(controller.State.PreferredDeviceId);
        Assert.False(controller.State.HasPreferredDevice);
        Assert.Equal(Speaker, controller.State.CurrentDevice);
        Assert.False(controller.State.IsExternalOutput);
        Assert.Equal([BtHeadphones.Id, null], platform.PreferredDeviceHistory);
    }

    [Fact]
    public async Task Selecting_missing_device_returns_false_and_keeps_default()
    {
        var platform = new FakeAudioOutputPlatform([Speaker]);
        using var controller = new AudioOutputController(platform);

        var ok = await controller.SelectDeviceAsync(999);

        Assert.False(ok);
        Assert.Null(controller.State.PreferredDeviceId);
        Assert.Equal(Speaker, controller.State.CurrentDevice);
        Assert.Contains((int?)null, platform.PreferredDeviceHistory);
    }

    [Fact]
    public async Task Open_switcher_uses_system_dialog_when_available_and_falls_back_to_custom_sheet()
    {
        var platform = new FakeAudioOutputPlatform([Speaker, Wired]);
        using var controller = new AudioOutputController(platform);
        var customOpened = 0;

        platform.SystemSwitcherResult = true;
        var usedSystem = await controller.OpenSwitcherAsync(() =>
        {
            customOpened++;
            return Task.CompletedTask;
        });
        Assert.True(usedSystem);
        Assert.Equal(0, customOpened);

        platform.SystemSwitcherResult = false;
        usedSystem = await controller.OpenSwitcherAsync(() =>
        {
            customOpened++;
            return Task.CompletedTask;
        });
        Assert.False(usedSystem);
        Assert.Equal(1, customOpened);

        platform.ThrowOnSystemSwitcher = true;
        usedSystem = await controller.OpenSwitcherAsync(() =>
        {
            customOpened++;
            return Task.CompletedTask;
        });
        Assert.False(usedSystem);
        Assert.Equal(2, customOpened);
    }

    [Fact]
    public void System_route_hint_overrides_default_priority_when_no_manual_preference_is_set()
    {
        var platform = new FakeAudioOutputPlatform([Speaker, BtHeadphones])
        {
            ActiveSystemRoute = new AudioOutputRouteHint(AudioOutputKind.Speaker, "Phone Speaker")
        };
        using var controller = new AudioOutputController(platform);

        Assert.Equal(Speaker, controller.State.CurrentDevice);
        Assert.False(controller.State.IsExternalOutput);

        platform.SetRouteAndNotify(new AudioOutputRouteHint(AudioOutputKind.Bluetooth, "Sony WH-1000XM5"));
        Assert.Equal(BtHeadphones, controller.State.CurrentDevice);
        Assert.True(controller.State.IsExternalOutput);
    }

    [Fact]
    public void Classifier_normalizes_phone_model_names_to_readable_localized_labels()
    {
        Assert.Equal("Speaker", AudioOutputDeviceClassifier.NormalizeName(AudioOutputKind.Speaker, "Pixel 7", "Pixel 7"));
        Assert.Equal("Wired headphones", AudioOutputDeviceClassifier.NormalizeName(AudioOutputKind.Wired, "Pixel 7", "Pixel 7"));
        Assert.Equal("Wired headphones", AudioOutputDeviceClassifier.NormalizeName(AudioOutputKind.Wired, "", "Pixel 7"));
        Assert.Equal("Sony WH-1000XM5", AudioOutputDeviceClassifier.NormalizeName(AudioOutputKind.Bluetooth, " Sony WH-1000XM5 ", "Pixel 7"));
        Assert.Equal("Bluetooth", AudioOutputDeviceClassifier.NormalizeName(AudioOutputKind.Bluetooth, null, "Pixel 7"));
        Assert.Equal("USB audio", AudioOutputDeviceClassifier.NormalizeName(AudioOutputKind.Usb, "   ", "Pixel 7"));

        using (new UiCultureScope("pl-PL"))
        {
            Assert.Equal("Głośnik", AudioOutputDeviceClassifier.NormalizeName(AudioOutputKind.Speaker, "Pixel 7", "Pixel 7"));
            Assert.Equal("Słuchawki przewodowe", AudioOutputDeviceClassifier.NormalizeName(AudioOutputKind.Wired, "Pixel 7", "Pixel 7"));
            Assert.Equal("Audio USB", AudioOutputDeviceClassifier.NormalizeName(AudioOutputKind.Usb, "   ", "Pixel 7"));
        }
    }

    [Fact]
    public void Now_playing_and_mini_player_view_models_track_output_name_kind_and_accent_flag()
    {
        var library = VmFixtures.Library();
        var playback = new FakePlaybackController();
        playback.SetStatus(FakePlaybackController.StatusOf(library.FindTrack("t1")!, VmFixtures.P1));
        var platform = new FakeAudioOutputPlatform([Speaker]);
        using var audioOutput = new AudioOutputController(platform);

        var dispatched = new List<Action>();
        var nowPlaying = new NowPlayingViewModel(
            playback,
            new PlayerCovers(new FallbackCoverArtSource()),
            new FakeLibraryProvider(library),
            dispatched.Add,
            audioOutput);
        var miniPlayer = new MiniPlayerViewModel(
            playback,
            new FakeNavigator(),
            new PlayerCovers(new FallbackCoverArtSource()),
            dispatched.Add,
            audioOutput);

        nowPlaying.Attach();
        Assert.Equal("Speaker", nowPlaying.AudioOutputName);
        Assert.Equal(AudioOutputKind.Speaker, nowPlaying.AudioOutputKind);
        Assert.False(nowPlaying.IsExternalAudioOutput);
        Assert.Equal("Speaker", miniPlayer.AudioOutputName);
        Assert.Equal(AudioOutputKind.Speaker, miniPlayer.AudioOutputKind);
        Assert.False(miniPlayer.IsExternalAudioOutput);

        dispatched.Clear();
        platform.SetDevices([Speaker, BtHeadphones]);
        Assert.Equal(2, dispatched.Count);
        foreach (var action in dispatched)
        {
            action();
        }

        Assert.Equal("Sony WH-1000XM5", nowPlaying.AudioOutputName);
        Assert.Equal(AudioOutputKind.Bluetooth, nowPlaying.AudioOutputKind);
        Assert.True(nowPlaying.IsExternalAudioOutput);
        Assert.Equal("Sony WH-1000XM5", miniPlayer.AudioOutputName);
        Assert.Equal(AudioOutputKind.Bluetooth, miniPlayer.AudioOutputKind);
        Assert.True(miniPlayer.IsExternalAudioOutput);

        // Po Detach NowPlayingViewModel nie dostaje kolejnych powiadomień o wyjściu dźwięku.
        nowPlaying.Detach();
        dispatched.Clear();
        platform.SetDevices([Speaker]);
        Assert.Single(dispatched); // tylko MiniPlayerViewModel (singleton)
        dispatched[0]();
        Assert.False(miniPlayer.IsExternalAudioOutput);
        Assert.True(nowPlaying.IsExternalAudioOutput);
    }

    private sealed class FakeAudioOutputPlatform : IAudioOutputPlatform
    {
        private IReadOnlyList<AudioOutputDevice> _devices;

        public FakeAudioOutputPlatform(IReadOnlyList<AudioOutputDevice>? initialDevices = null) =>
            _devices = initialDevices ?? [];

        public AudioOutputRouteHint? ActiveSystemRoute { get; set; }

        public bool SystemSwitcherResult { get; set; }

        public bool ThrowOnSystemSwitcher { get; set; }

        public List<int?> PreferredDeviceHistory { get; } = [];

        public event EventHandler? DevicesChanged;

        public IReadOnlyList<AudioOutputDevice> GetOutputDevices() => _devices;

        public AudioOutputRouteHint? GetActiveSystemRoute() => ActiveSystemRoute;

        public Task<bool> SetPreferredDeviceAsync(int? deviceId)
        {
            PreferredDeviceHistory.Add(deviceId);
            return Task.FromResult(true);
        }

        public bool TryOpenSystemSwitcher()
        {
            if (ThrowOnSystemSwitcher)
            {
                throw new InvalidOperationException("Dialog blocked");
            }

            return SystemSwitcherResult;
        }

        public void SetDevices(IReadOnlyList<AudioOutputDevice> devices)
        {
            _devices = devices;
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }

        public void SetRouteAndNotify(AudioOutputRouteHint? route)
        {
            ActiveSystemRoute = route;
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
