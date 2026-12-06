using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Sekcja „Aktualizacja aplikacji” na ekranie Ustawień: wersja zainstalowana, „Sprawdź aktualizacje”,
/// stan (aktualna / dostępna X.Y.Z / pobieranie / błąd), przycisk pobrania i instalacji oraz włącznik
/// sprawdzania przy starcie. Bez MAUI — testowany jednostkowo z fałszywym źródłem wydań i instalatorem.
/// </summary>
public sealed class AppUpdateSettingsViewModel : INotifyPropertyChanged
{
    private readonly AppUpdateService _service;
    private readonly Action<Action> _dispatch;
    private AppUpdateRelease? _available;
    private string? _verifiedApkPath;
    private string _statusMessage = string.Empty;
    private bool _isBusy;
    private bool _checkOnStartup = true;

    /// <param name="dispatch">Przeniesienie zmian stanu do wątku UI (postęp pobierania przychodzi z wątku w tle).</param>
    public AppUpdateSettingsViewModel(AppUpdateService service, Action<Action>? dispatch = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _dispatch = dispatch ?? (action => action());
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string InstalledVersionText => $"Zainstalowana wersja: {_service.InstalledVersionText}";

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsNotBusy));
            }
        }
    }

    public bool IsNotBusy => !IsBusy;

    /// <summary>Nowsza wersja znaleziona przy ostatnim sprawdzeniu.</summary>
    public AppUpdateRelease? AvailableRelease
    {
        get => _available;
        private set
        {
            if (!Equals(_available, value))
            {
                _available = value;
                _verifiedApkPath = null;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsUpdateAvailable));
                OnPropertyChanged(nameof(InstallButtonText));
            }
        }
    }

    public bool IsUpdateAvailable => AvailableRelease is not null;

    public string InstallButtonText => AvailableRelease is { } release
        ? $"Pobierz i zainstaluj {release.Version}"
        : "Pobierz i zainstaluj";

    public bool CheckOnStartup
    {
        get => _checkOnStartup;
        set
        {
            if (value == _checkOnStartup)
            {
                return;
            }

            try
            {
                _service.Store.Save(_service.Store.Load() with { CheckOnStartup = value });
                _checkOnStartup = value;
            }
            catch (Exception ex)
            {
                StatusMessage = $"Nie udało się zmienić ustawienia: {ex.Message}";
            }

            OnPropertyChanged();
        }
    }

    public void Load()
    {
        try
        {
            _checkOnStartup = _service.Store.Load().CheckOnStartup;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Nie udało się wczytać ustawień aktualizacji: {ex.Message}";
        }

        OnPropertyChanged(nameof(CheckOnStartup));
        OnPropertyChanged(nameof(InstalledVersionText));
    }

    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusMessage = "Sprawdzanie aktualizacji…";
        try
        {
            var result = await _service.CheckAsync(cancellationToken).ConfigureAwait(false);
            _dispatch(() =>
            {
                AvailableRelease = result.Outcome == AppUpdateCheckOutcome.Available ? result.Release : null;
                StatusMessage = result.Message;
            });
        }
        catch (OperationCanceledException)
        {
            _dispatch(() => StatusMessage = "Przerwano sprawdzanie aktualizacji.");
        }
        catch (Exception ex)
        {
            _dispatch(() => StatusMessage = $"Nie udało się sprawdzić aktualizacji: {ex.Message}");
        }
        finally
        {
            _dispatch(() => IsBusy = false);
        }
    }

    public async Task InstallAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy || AvailableRelease is not { } release)
        {
            return;
        }

        IsBusy = true;
        try
        {
            AppUpdateInstallResult result;
            if (_verifiedApkPath is { } path && File.Exists(path))
            {
                // Plik już zweryfikowany (np. użytkownik wrócił po nadaniu zgody na instalację).
                result = _service.InstallVerified(path, release.Version);
            }
            else
            {
                StatusMessage = $"Pobieranie wersji {release.Version}…";
                var progress = new InlineProgress(fraction => _dispatch(() =>
                    StatusMessage = string.Create(
                        CultureInfo.InvariantCulture,
                        $"Pobieranie wersji {release.Version}… {Math.Clamp((int)(fraction * 100), 0, 100)}%")));
                result = await _service.DownloadAndInstallAsync(release, progress, cancellationToken).ConfigureAwait(false);
            }

            _dispatch(() =>
            {
                _verifiedApkPath = result.ApkPath;
                StatusMessage = result.Message;
            });
        }
        catch (OperationCanceledException)
        {
            _dispatch(() => StatusMessage = "Przerwano pobieranie aktualizacji.");
        }
        catch (Exception ex)
        {
            _dispatch(() => StatusMessage = $"Nie udało się pobrać aktualizacji: {ex.Message}");
        }
        finally
        {
            _dispatch(() => IsBusy = false);
        }
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Postęp zgłaszany od razu (bez kontekstu synchronizacji); do UI trafia przez dispatch.</summary>
    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        private int _lastPercent = -1;

        public void Report(double value)
        {
            var percent = (int)(value * 100);
            if (percent != _lastPercent)
            {
                _lastPercent = percent;
                report(value);
            }
        }
    }
}
