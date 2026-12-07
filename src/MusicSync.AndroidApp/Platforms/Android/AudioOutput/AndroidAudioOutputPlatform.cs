using Android.Content;
using Android.Media;
using Android.OS;
using AndroidX.MediaRouter.App;
using AndroidX.MediaRouter.Media;
using MusicSync.AndroidApp.Playback;
using MusicSync.AndroidApp.Services.Player;
using AndroidLog = Android.Util.Log;
using AndroidMediaRouter = AndroidX.MediaRouter.Media.MediaRouter;

namespace MusicSync.AndroidApp.AudioOutput;

/// <summary>
/// Platformowa implementacja wyboru wyjścia dźwięku na Androidzie: lista z <see cref="AudioManager"/>,
/// powiadomienia o podłączeniu/odłączeniu z <see cref="AudioDeviceCallback"/> oraz
/// <see cref="AndroidX.MediaRouter.Media.MediaRouter"/>, sterowanie trasą ExoPlayera przez
/// <c>setPreferredAudioDevice</c> i próba otwarcia systemowego okna wyboru wyjścia.
/// </summary>
public sealed class AndroidAudioOutputPlatform : IAudioOutputPlatform, IDisposable
{
    private const string LogTag = "MusicSyncAudioOutput";

    private readonly Context _context;
    private readonly AudioManager? _audioManager;
    private readonly AndroidPlaybackController _playbackController;
    private readonly Handler _mainHandler = new(Looper.MainLooper!);
    private readonly DeviceChangeCallback _deviceCallback;
    private readonly RouteChangeCallback _routeCallback;

    private AndroidMediaRouter? _mediaRouter;
    private volatile AudioOutputRouteHint? _cachedRouteHint;

    public AndroidAudioOutputPlatform(Context context, AndroidPlaybackController playbackController)
    {
        _context = context?.ApplicationContext ?? throw new ArgumentNullException(nameof(context));
        _playbackController = playbackController ?? throw new ArgumentNullException(nameof(playbackController));
        _audioManager = _context.GetSystemService(Context.AudioService) as AudioManager;
        _deviceCallback = new DeviceChangeCallback(this);
        _routeCallback = new RouteChangeCallback(this);

        _audioManager?.RegisterAudioDeviceCallback(_deviceCallback, _mainHandler);
        RunOnMain(() => InitializeMediaRouter());
    }

    public event EventHandler? DevicesChanged;

    public IReadOnlyList<AudioOutputDevice> GetOutputDevices()
    {
        if (_audioManager is null)
        {
            return [AudioOutputState.DefaultSpeaker];
        }

        var raw = _audioManager.GetDevices(GetDevicesTargets.Outputs);
        if (raw is null || raw.Length == 0)
        {
            return [AudioOutputState.DefaultSpeaker];
        }

        var result = new List<AudioOutputDevice>(raw.Length);
        var model = Android.OS.Build.Model;
        foreach (var info in raw)
        {
            if (info is null || MapKind(info.Type) is not { } kind)
            {
                continue;
            }

            var name = AudioOutputDeviceClassifier.NormalizeName(kind, info.ProductName?.ToString(), model);
            result.Add(new AudioOutputDevice(info.Id, name, kind));
        }

        return result.Count > 0 ? result : [AudioOutputState.DefaultSpeaker];
    }

    public AudioOutputRouteHint? GetActiveSystemRoute()
    {
        if (Looper.MyLooper() == Looper.MainLooper && _mediaRouter is not null)
        {
            _cachedRouteHint = MapRouteHint(_mediaRouter.SelectedRoute);
        }

        return _cachedRouteHint;
    }

    public async Task<bool> SetPreferredDeviceAsync(int? deviceId)
    {
        if (deviceId is null)
        {
            return await _playbackController.SetPreferredAudioDeviceAsync(null).ConfigureAwait(false);
        }

        var target = _audioManager?
            .GetDevices(GetDevicesTargets.Outputs)?
            .FirstOrDefault(d => d is not null && d.Id == deviceId.Value);
        if (target is null)
        {
            return false;
        }

        return await _playbackController.SetPreferredAudioDeviceAsync(target).ConfigureAwait(false);
    }

    public bool TryOpenSystemSwitcher()
    {
        try
        {
            if (Looper.MyLooper() != Looper.MainLooper)
            {
                return MainThread.InvokeOnMainThreadAsync(TryShowSystemDialogOnMainThread)
                    .GetAwaiter()
                    .GetResult();
            }

            return TryShowSystemDialogOnMainThread();
        }
        catch (Exception ex)
        {
            AndroidLog.Warn(LogTag, $"Błąd otwarcia systemowego okna wyjścia audio: {ex.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        _audioManager?.UnregisterAudioDeviceCallback(_deviceCallback);
        RunOnMain(() =>
        {
            try
            {
                _mediaRouter?.RemoveCallback(_routeCallback);
            }
            catch (Exception)
            {
                // Ignorujemy błędy sprzątania przy zamykaniu kontenera DI.
            }
        });
        _deviceCallback.Dispose();
        _routeCallback.Dispose();
    }

    private bool TryShowSystemDialogOnMainThread()
    {
        var context = Platform.CurrentActivity ?? _context;
        var shown = SystemOutputSwitcherDialogController.ShowDialog(context);
        AndroidLog.Info(LogTag, $"SystemOutputSwitcherDialogController.ShowDialog => {shown}");
        return shown;
    }

    private void InitializeMediaRouter()
    {
        try
        {
            _mediaRouter = AndroidMediaRouter.GetInstance(_context);
            var selector = new MediaRouteSelector.Builder()
                .AddControlCategory(MediaControlIntent.CategoryLiveAudio)!
                .Build();
            _mediaRouter.AddCallback(selector, _routeCallback);
            _cachedRouteHint = MapRouteHint(_mediaRouter.SelectedRoute);
        }
        catch (Exception ex)
        {
            AndroidLog.Warn(LogTag, $"MediaRouter niedostępny: {ex.Message}");
        }
    }

    private void RunOnMain(Action action)
    {
        if (Looper.MyLooper() == Looper.MainLooper)
        {
            action();
        }
        else
        {
            _mainHandler.Post(action);
        }
    }

    private void RaiseDevicesChanged()
    {
        if (Looper.MyLooper() == Looper.MainLooper && _mediaRouter is not null)
        {
            _cachedRouteHint = MapRouteHint(_mediaRouter.SelectedRoute);
        }

        DevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    private static AudioOutputKind? MapKind(AudioDeviceType type)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(31)
            && (type == AudioDeviceType.BleHeadset || type == AudioDeviceType.BleSpeaker))
        {
            return AudioOutputKind.Bluetooth;
        }

        return type switch
        {
            AudioDeviceType.BuiltinSpeaker => AudioOutputKind.Speaker,
            AudioDeviceType.WiredHeadset
                or AudioDeviceType.WiredHeadphones
                or AudioDeviceType.LineAnalog
                or AudioDeviceType.LineDigital => AudioOutputKind.Wired,
            AudioDeviceType.BluetoothA2dp
                or AudioDeviceType.HearingAid => AudioOutputKind.Bluetooth,
            AudioDeviceType.UsbDevice
                or AudioDeviceType.UsbAccessory
                or AudioDeviceType.UsbHeadset => AudioOutputKind.Usb,
            _ => null
        };
    }

    private static AudioOutputRouteHint? MapRouteHint(AndroidMediaRouter.RouteInfo? route)
    {
        if (route is null)
        {
            return null;
        }

        var kind = route.DeviceType switch
        {
            AndroidMediaRouter.RouteInfo.DeviceTypeBuiltinSpeaker => AudioOutputKind.Speaker,
            AndroidMediaRouter.RouteInfo.DeviceTypeWiredHeadset
                or AndroidMediaRouter.RouteInfo.DeviceTypeWiredHeadphones => AudioOutputKind.Wired,
            AndroidMediaRouter.RouteInfo.DeviceTypeBluetoothA2dp
                or AndroidMediaRouter.RouteInfo.DeviceTypeBleHeadset
                or AndroidMediaRouter.RouteInfo.DeviceTypeHearingAid => AudioOutputKind.Bluetooth,
            AndroidMediaRouter.RouteInfo.DeviceTypeUsbDevice
                or AndroidMediaRouter.RouteInfo.DeviceTypeUsbAccessory
                or AndroidMediaRouter.RouteInfo.DeviceTypeUsbHeadset => AudioOutputKind.Usb,
            _ => (AudioOutputKind?)null
        };

        if (kind is null)
        {
            return null;
        }

        var normalized = AudioOutputDeviceClassifier.NormalizeName(kind.Value, route.Name, Android.OS.Build.Model);
        return new AudioOutputRouteHint(kind.Value, normalized);
    }

    private sealed class DeviceChangeCallback(AndroidAudioOutputPlatform owner) : AudioDeviceCallback
    {
        public override void OnAudioDevicesAdded(AudioDeviceInfo[]? addedDevices) => owner.RaiseDevicesChanged();

        public override void OnAudioDevicesRemoved(AudioDeviceInfo[]? removedDevices) => owner.RaiseDevicesChanged();
    }

    private sealed class RouteChangeCallback(AndroidAudioOutputPlatform owner) : AndroidMediaRouter.Callback
    {
        public override void OnRouteSelected(AndroidMediaRouter router, AndroidMediaRouter.RouteInfo route, int reason) =>
            owner.RaiseDevicesChanged();

        public override void OnRouteChanged(AndroidMediaRouter router, AndroidMediaRouter.RouteInfo route) =>
            owner.RaiseDevicesChanged();
    }
}
