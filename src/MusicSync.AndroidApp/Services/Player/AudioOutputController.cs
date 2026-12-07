namespace MusicSync.AndroidApp.Services.Player;

/// <summary>
/// Utrzymuje spójną listę dostępnych wyjść dźwięku, otwiera systemowe okno wyboru (albo wskazany arkusz)
/// oraz pilnuje powrotu do wyjścia domyślnego, gdy ręcznie wybrane urządzenie zniknie z systemu.
/// </summary>
public sealed class AudioOutputController : IAudioOutputController, IDisposable
{
    private readonly IAudioOutputPlatform _platform;
    private readonly object _gate = new();
    private int? _preferredDeviceId;
    private AudioOutputState _state = AudioOutputState.Default;

    public AudioOutputController(IAudioOutputPlatform platform)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _platform.DevicesChanged += OnPlatformDevicesChanged;
        Refresh();
    }

    public AudioOutputState State => _state;

    public event EventHandler<AudioOutputState>? StateChanged;

    public void Refresh()
    {
        var rawDevices = _platform.GetOutputDevices();
        var routeHint = _platform.GetActiveSystemRoute();
        var clearPlatformPreference = false;
        AudioOutputState? nextState = null;

        lock (_gate)
        {
            var devices = NormalizeAndSort(rawDevices);
            AudioOutputDevice? current = null;

            if (_preferredDeviceId is { } prefId)
            {
                current = devices.FirstOrDefault(d => d.Id == prefId);
                if (current is null)
                {
                    // Wybrane urządzenie zostało odłączone — wracamy do domyślnego routingu systemu.
                    _preferredDeviceId = null;
                    clearPlatformPreference = true;
                }
            }

            current ??= ResolveDefaultDevice(devices, routeHint);
            var candidate = new AudioOutputState(devices, current, _preferredDeviceId);
            if (!StatesEqual(_state, candidate))
            {
                _state = candidate;
                nextState = candidate;
            }
        }

        if (clearPlatformPreference)
        {
            _ = ClearPreferredDeviceSafeAsync();
        }

        if (nextState is not null)
        {
            StateChanged?.Invoke(this, nextState);
        }
    }

    public async Task<bool> SelectDeviceAsync(int deviceId)
    {
        Refresh();
        var devices = NormalizeAndSort(_platform.GetOutputDevices());
        var selected = devices.FirstOrDefault(d => d.Id == deviceId);
        if (selected is null)
        {
            lock (_gate)
            {
                _preferredDeviceId = null;
            }

            await ClearPreferredDeviceSafeAsync().ConfigureAwait(false);
            Refresh();
            return false;
        }

        if (!await _platform.SetPreferredDeviceAsync(deviceId).ConfigureAwait(false))
        {
            return false;
        }

        AudioOutputState? nextState = null;
        lock (_gate)
        {
            _preferredDeviceId = deviceId;
            var candidate = new AudioOutputState(devices, selected, deviceId);
            if (!StatesEqual(_state, candidate))
            {
                _state = candidate;
                nextState = candidate;
            }
        }

        if (nextState is not null)
        {
            StateChanged?.Invoke(this, nextState);
        }

        return true;
    }

    public async Task ResetToDefaultAsync()
    {
        await _platform.SetPreferredDeviceAsync(null).ConfigureAwait(false);
        lock (_gate)
        {
            _preferredDeviceId = null;
        }

        Refresh();
    }

    public async Task<bool> OpenSwitcherAsync(Func<Task> openCustomSheetAsync)
    {
        ArgumentNullException.ThrowIfNull(openCustomSheetAsync);

        var openedSystem = false;
        try
        {
            openedSystem = _platform.TryOpenSystemSwitcher();
        }
        catch (Exception)
        {
            openedSystem = false;
        }

        Refresh();
        if (openedSystem)
        {
            return true;
        }

        await openCustomSheetAsync().ConfigureAwait(false);
        return false;
    }

    public void Dispose() => _platform.DevicesChanged -= OnPlatformDevicesChanged;

    private void OnPlatformDevicesChanged(object? sender, EventArgs e) => Refresh();

    private async Task ClearPreferredDeviceSafeAsync()
    {
        try
        {
            await _platform.SetPreferredDeviceAsync(null).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Odłączone urządzenie nie może zatrzymać odtwarzania ani wywołać wyjątku przy resecie.
        }
    }

    private static IReadOnlyList<AudioOutputDevice> NormalizeAndSort(IReadOnlyList<AudioOutputDevice> rawDevices)
    {
        var seenIds = new HashSet<int>();
        var result = new List<AudioOutputDevice>(rawDevices.Count);
        foreach (var device in rawDevices)
        {
            if (device is not null && seenIds.Add(device.Id))
            {
                result.Add(device);
            }
        }

        result.Sort(static (a, b) =>
        {
            var p = AudioOutputDeviceClassifier.SortPriority(a.Kind)
                .CompareTo(AudioOutputDeviceClassifier.SortPriority(b.Kind));
            if (p != 0)
            {
                return p;
            }

            var nameCmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
            return nameCmp != 0 ? nameCmp : a.Id.CompareTo(b.Id);
        });

        return result;
    }

    private static AudioOutputDevice ResolveDefaultDevice(
        IReadOnlyList<AudioOutputDevice> devices,
        AudioOutputRouteHint? routeHint)
    {
        if (devices.Count == 0)
        {
            return AudioOutputState.DefaultSpeaker;
        }

        if (routeHint is not null)
        {
            if (!string.IsNullOrWhiteSpace(routeHint.Name))
            {
                var exact = devices.FirstOrDefault(d =>
                    d.Kind == routeHint.Kind
                    && string.Equals(d.Name, routeHint.Name.Trim(), StringComparison.OrdinalIgnoreCase));
                if (exact is not null)
                {
                    return exact;
                }
            }

            var byKind = devices.FirstOrDefault(d => d.Kind == routeHint.Kind);
            if (byKind is not null)
            {
                return byKind;
            }
        }

        return devices[0];
    }

    private static bool StatesEqual(AudioOutputState left, AudioOutputState right)
    {
        if (left.PreferredDeviceId != right.PreferredDeviceId
            || left.CurrentDevice != right.CurrentDevice
            || left.Devices.Count != right.Devices.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Devices.Count; i++)
        {
            if (left.Devices[i] != right.Devices[i])
            {
                return false;
            }
        }

        return true;
    }
}
