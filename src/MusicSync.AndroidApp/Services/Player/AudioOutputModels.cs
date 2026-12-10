using MusicSync.AndroidApp.Resources.Strings;
using PlayerStrings = MusicSync.AndroidApp.Resources.Strings.Player;

namespace MusicSync.AndroidApp.Services.Player;

/// <summary>Typ wyjścia dźwięku obsługiwany w odtwarzaczu lokalnym.</summary>
public enum AudioOutputKind
{
    Speaker,
    Wired,
    Bluetooth,
    Usb,
    Other
}

/// <summary>Dostępne urządzenie wyjściowe dźwięku z identyfikatorem systemowym <see cref="Id"/>.</summary>
public sealed record AudioOutputDevice(int Id, string Name, AudioOutputKind Kind);

/// <summary>Wskazówka z systemowego routera audio (<c>MediaRouter.SelectedRoute</c>).</summary>
public sealed record AudioOutputRouteHint(AudioOutputKind Kind, string? Name);

/// <summary>Migawka bieżącej listy wyjść, wybranego wyjścia oraz ewentualnego ręcznego przypięcia.</summary>
public sealed record AudioOutputState(
    IReadOnlyList<AudioOutputDevice> Devices,
    AudioOutputDevice CurrentDevice,
    int? PreferredDeviceId)
{
    public static AudioOutputDevice DefaultSpeaker => new(0, PlayerStrings.AudioOutputSpeaker, AudioOutputKind.Speaker);

    public static AudioOutputState Default => new([DefaultSpeaker], DefaultSpeaker, null);

    public bool IsExternalOutput => CurrentDevice.Kind != AudioOutputKind.Speaker;

    public bool HasPreferredDevice => PreferredDeviceId is not null;
}

/// <summary>Abstakcja platformowa wyjść audio Androida (AudioManager, ExoPlayer i MediaRouter).</summary>
public interface IAudioOutputPlatform
{
    /// <summary>Zdarzenie przy podłączeniu/odłączeniu urządzenia lub zmianie aktywnej trasy w systemie.</summary>
    event EventHandler? DevicesChanged;

    IReadOnlyList<AudioOutputDevice> GetOutputDevices();

    AudioOutputRouteHint? GetActiveSystemRoute();

    Task<bool> SetPreferredDeviceAsync(int? deviceId);

    /// <summary>Otwiera systemowe okno wyboru wyjścia; zwraca <c>false</c>, gdy system go nie pokaże.</summary>
    bool TryOpenSystemSwitcher();
}

/// <summary>Zarządza wyborem wyjścia dźwięku i powiadamia widoki o bieżącym urządzeniu.</summary>
public interface IAudioOutputController
{
    AudioOutputState State { get; }

    event EventHandler<AudioOutputState>? StateChanged;

    void Refresh();

    Task<bool> SelectDeviceAsync(int deviceId);

    Task ResetToDefaultAsync();

    Task<bool> OpenSwitcherAsync(Func<Task> openCustomSheetAsync);
}

/// <summary>Czysta logika nazewnictwa i priorytetów wyjść dźwięku (bez zależności Androida).</summary>
public static class AudioOutputDeviceClassifier
{
    public static string NormalizeName(AudioOutputKind kind, string? rawName, string? deviceModelName)
    {
        var trimmed = rawName?.Trim();
        var isPhoneModel = !string.IsNullOrWhiteSpace(trimmed)
            && !string.IsNullOrWhiteSpace(deviceModelName)
            && string.Equals(trimmed, deviceModelName.Trim(), StringComparison.OrdinalIgnoreCase);

        if (kind == AudioOutputKind.Speaker)
        {
            return PlayerStrings.AudioOutputSpeaker;
        }

        if (string.IsNullOrWhiteSpace(trimmed) || isPhoneModel)
        {
            return kind switch
            {
                AudioOutputKind.Wired => PlayerStrings.AudioOutputWiredDefault,
                AudioOutputKind.Bluetooth => "Bluetooth",
                AudioOutputKind.Usb => PlayerStrings.AudioOutputUsbDefault,
                _ => PlayerStrings.AudioOutputOtherDefault
            };
        }

        return trimmed;
    }

    public static string KindLabel(AudioOutputKind kind) => kind switch
    {
        AudioOutputKind.Speaker => PlayerStrings.AudioOutputKindSpeaker,
        AudioOutputKind.Wired => PlayerStrings.AudioOutputKindWired,
        AudioOutputKind.Bluetooth => "Bluetooth",
        AudioOutputKind.Usb => PlayerStrings.AudioOutputKindUsb,
        _ => PlayerStrings.AudioOutputKindOther
    };

    public static int SortPriority(AudioOutputKind kind) => kind switch
    {
        AudioOutputKind.Bluetooth => 0,
        AudioOutputKind.Usb => 1,
        AudioOutputKind.Wired => 2,
        AudioOutputKind.Speaker => 3,
        _ => 4
    };
}
