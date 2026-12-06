using Android.Content;
using Android.Content.PM;
using AndroidX.Core.Content;

namespace MusicSync.AndroidApp.Playback;

/// <summary>
/// Zgoda na odczyt plików audio: READ_MEDIA_AUDIO od Androida 13 (API 33), wcześniej
/// READ_EXTERNAL_STORAGE (w manifeście z maxSdkVersion=32). Obie są w manifeście (MS-51).
/// </summary>
public sealed class ReadMediaAudioPermission : Permissions.BasePlatformPermission
{
    public static string PermissionName => OperatingSystem.IsAndroidVersionAtLeast(33)
        ? Android.Manifest.Permission.ReadMediaAudio
        : Android.Manifest.Permission.ReadExternalStorage;

    public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
        [(PermissionName, true)];
}

/// <summary>Zgoda przez MAUI <see cref="Permissions"/> (obsługuje wynik okna systemowego).</summary>
public sealed class AndroidMediaPermission : IMediaPermission
{
    private readonly Context _context;

    public AndroidMediaPermission(Context context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public MediaPermissionStatus Check() =>
        ContextCompat.CheckSelfPermission(_context, ReadMediaAudioPermission.PermissionName) == Permission.Granted
            ? MediaPermissionStatus.Granted
            : MediaPermissionStatus.Denied;

    public async Task<MediaPermissionStatus> RequestAsync()
    {
        var status = await MainThread.InvokeOnMainThreadAsync(Permissions.RequestAsync<ReadMediaAudioPermission>);
        return status == PermissionStatus.Granted ? MediaPermissionStatus.Granted : MediaPermissionStatus.Denied;
    }

    /// <summary>
    /// Android pokazuje okno zgody ponownie tylko, gdy „należy wyjaśnić” (po jednej odmowie).
    /// Po drugiej odmowie zwraca <c>false</c> i zostają ustawienia aplikacji.
    /// </summary>
    public bool CanAskAgain() => Permissions.ShouldShowRationale<ReadMediaAudioPermission>();

    public void OpenAppSettings() => AppInfo.Current.ShowSettingsUI();
}

/// <summary>Czy o zgodę już raz zapytano — w Preferences, żeby nie pytać przy każdym wejściu.</summary>
public sealed class PreferencesMediaPermissionPromptStore : IMediaPermissionPromptStore
{
    private const string AskedKey = "musicsync.media_permission.asked";

    public bool WasAsked
    {
        get => Preferences.Default.Get(AskedKey, false);
        set => Preferences.Default.Set(AskedKey, value);
    }
}
