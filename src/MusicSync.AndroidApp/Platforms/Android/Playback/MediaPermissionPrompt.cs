using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Playback;

/// <summary>Stan zgody na odczyt plików audio (READ_MEDIA_AUDIO / READ_EXTERNAL_STORAGE).</summary>
public enum MediaPermissionStatus
{
    Granted,
    Denied
}

/// <summary>
/// Zgoda na odczyt plików audio innych właścicieli w MediaStore. Bez niej aplikacja widzi tylko pliki,
/// które sama zapisała w tej instalacji; po ponownej instalacji utwory z <c>Music/MusicSync/All</c>
/// należą do poprzedniej instalacji i bez zgody są niewidoczne.
/// </summary>
public interface IMediaPermission
{
    MediaPermissionStatus Check();

    /// <summary>Pokazuje systemowe okno zgody (albo od razu zwraca wynik, gdy Android już nie pyta).</summary>
    Task<MediaPermissionStatus> RequestAsync();

    /// <summary><c>false</c>, gdy Android nie pokaże już okna zgody (odmowa „nie pytaj ponownie”).</summary>
    bool CanAskAgain();

    /// <summary>Otwiera ustawienia aplikacji, gdzie użytkownik może sam włączyć zgodę.</summary>
    void OpenAppSettings();
}

/// <summary>Zapamiętuje, że o zgodę już raz zapytano (pytamy sami tylko przy pierwszym wejściu).</summary>
public interface IMediaPermissionPromptStore
{
    bool WasAsked { get; set; }
}

/// <summary>
/// Pasek zgody na zakładce „Odtwarzacz” (MS-51): przy pierwszym wejściu prosi o zgodę z wyjaśnieniem;
/// po odmowie aplikacja działa dalej i pokazuje komunikat z przyciskiem ponowienia.
/// Logika bez Androida, testowana w net10.0.
/// </summary>
public sealed class MediaPermissionPrompt : PlayerObservable
{
    public const string DeniedMessage =
        "Bez zgody na dostęp do muzyki odtwarzacz widzi tylko utwory pobrane w tej instalacji. " +
        "Utwory z poprzedniej instalacji (Music/MusicSync/All) pojawią się po przyznaniu zgody.";

    public const string SettingsMessage =
        "Android nie pokaże już okna zgody. W otwartych ustawieniach wybierz Uprawnienia → Muzyka i dźwięk → Zezwól, " +
        "a potem wróć do MusicSync.";

    private readonly IMediaPermission _permission;
    private readonly IMediaPermissionPromptStore _store;
    private bool _isVisible;
    private string _message = DeniedMessage;
    private bool _isBusy;

    public MediaPermissionPrompt(IMediaPermission permission, IMediaPermissionPromptStore store)
    {
        _permission = permission ?? throw new ArgumentNullException(nameof(permission));
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    /// <summary>Pasek z komunikatem i przyciskiem „Zezwól” jest widoczny tylko bez zgody.</summary>
    public bool IsVisible
    {
        get => _isVisible;
        private set => SetProperty(ref _isVisible, value);
    }

    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>
    /// Wywoływane przy każdym pokazaniu zakładki i po powrocie do aplikacji. Przy pierwszym wejściu
    /// prosi o zgodę; później tylko sprawdza stan (zgodę mogła dać w ustawieniach).
    /// Zwraca <c>true</c>, gdy zgoda jest — wtedy biblioteka po odświeżeniu widzi wszystkie pliki.
    /// </summary>
    public async Task<bool> OnAppearingAsync()
    {
        if (SafeCheck() == MediaPermissionStatus.Granted)
        {
            Hide();
            return true;
        }

        if (!_store.WasAsked)
        {
            _store.WasAsked = true;
            return await RequestAsync();
        }

        Show(DeniedMessage);
        return false;
    }

    /// <summary>
    /// Przycisk „Zezwól”: ponawia prośbę, a gdy Android już nie pyta — otwiera ustawienia aplikacji.
    /// Zwraca <c>true</c>, gdy zgoda została przyznana (strona odświeża wtedy bibliotekę).
    /// </summary>
    public async Task<bool> RetryAsync()
    {
        if (_isBusy)
        {
            return false;
        }

        if (SafeCheck() == MediaPermissionStatus.Granted)
        {
            Hide();
            return true;
        }

        bool canAsk;
        try
        {
            canAsk = _permission.CanAskAgain();
        }
        catch (Exception)
        {
            canAsk = true;
        }

        if (!canAsk && _store.WasAsked)
        {
            try
            {
                _permission.OpenAppSettings();
            }
            catch (Exception)
            {
                // Brak ekranu ustawień nie może zamknąć aplikacji; komunikat mówi, co zrobić ręcznie.
            }

            Show(SettingsMessage);
            return false;
        }

        _store.WasAsked = true;
        return await RequestAsync();
    }

    private async Task<bool> RequestAsync()
    {
        _isBusy = true;
        MediaPermissionStatus status;
        try
        {
            status = await _permission.RequestAsync();
        }
        catch (Exception)
        {
            // Np. brak uprawnienia w manifeście: aplikacja działa dalej, tylko bez cudzych plików.
            status = MediaPermissionStatus.Denied;
        }
        finally
        {
            _isBusy = false;
        }

        if (status == MediaPermissionStatus.Granted)
        {
            Hide();
            return true;
        }

        Show(DeniedMessage);
        return false;
    }

    private MediaPermissionStatus SafeCheck()
    {
        try
        {
            return _permission.Check();
        }
        catch (Exception)
        {
            return MediaPermissionStatus.Denied;
        }
    }

    private void Show(string message)
    {
        Message = message;
        IsVisible = true;
    }

    private void Hide() => IsVisible = false;
}
