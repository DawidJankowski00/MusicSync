namespace MusicSync.AndroidApp.Services;

/// <summary>Ustawienie i stan sprawdzania aktualizacji aplikacji (na Androidzie: Preferences).</summary>
public sealed record AppUpdateState(
    bool CheckOnStartup = true,
    DateTimeOffset? LastCheckUtc = null,
    string? LastNotifiedVersion = null);

public interface IAppUpdateStateStore
{
    AppUpdateState Load();

    void Save(AppUpdateState state);
}

public enum AppInstallStart
{
    /// <summary>Otwarto systemowe okno instalacji; użytkownik sam potwierdza (albo rezygnuje).</summary>
    InstallerOpened,

    /// <summary>Brak zgody „Instaluj nieznane aplikacje”: otwarto to ustawienie, nic nie zainstalowano.</summary>
    PermissionRequired
}

/// <summary>Przekazanie zweryfikowanego APK do systemowego instalatora (na Androidzie: FileProvider + intencja).</summary>
public interface IAppUpdateInstaller
{
    AppInstallStart Install(string apkPath);
}

/// <summary>Powiadomienie o nowej wersji po sprawdzeniu przy starcie.</summary>
public interface IAppUpdateNotifier
{
    void NotifyUpdateAvailable(AppVersion version);
}

public enum AppUpdateCheckOutcome
{
    UpToDate,
    Available,
    NoRelease,
    Unavailable,
    RateLimited,
    InvalidRelease
}

public sealed record AppUpdateCheckResult(AppUpdateCheckOutcome Outcome, string Message, AppUpdateRelease? Release = null);

public enum AppUpdateInstallOutcome
{
    InstallerOpened,
    PermissionRequired,
    VerificationFailed,
    DownloadFailed,
    InstallFailed
}

/// <param name="ApkPath">Zweryfikowany plik (gdy pobieranie się udało) — do ponownego otwarcia instalatora bez pobierania.</param>
public sealed record AppUpdateInstallResult(AppUpdateInstallOutcome Outcome, string Message, string? ApkPath = null);

/// <summary>
/// Aktualizacja aplikacji z GitHub Releases: porównanie wersji, pobranie i weryfikacja APK, przekazanie
/// do systemowego instalatora i sprawdzanie przy starcie najwyżej raz dziennie. Bez Androida — platforma
/// jest za interfejsami <see cref="IAppUpdateInstaller"/>, <see cref="IAppUpdateNotifier"/> i <see cref="IAppUpdateStateStore"/>.
/// </summary>
public sealed class AppUpdateService
{
    /// <summary>Sprawdzanie przy starcie najwyżej raz na tyle czasu.</summary>
    public static readonly TimeSpan StartupCheckInterval = TimeSpan.FromDays(1);

    private readonly IAppUpdateReleaseSource _releases;
    private readonly AppUpdateDownloader _downloader;
    private readonly IAppUpdateInstaller _installer;
    private readonly IAppUpdateStateStore _store;
    private readonly IAppUpdateNotifier _notifier;
    private readonly string _installedVersion;

    public AppUpdateService(
        IAppUpdateReleaseSource releases,
        AppUpdateDownloader downloader,
        IAppUpdateInstaller installer,
        IAppUpdateStateStore store,
        IAppUpdateNotifier notifier,
        string installedVersion)
    {
        _releases = releases ?? throw new ArgumentNullException(nameof(releases));
        _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
        _installer = installer ?? throw new ArgumentNullException(nameof(installer));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _installedVersion = installedVersion ?? string.Empty;
    }

    /// <summary>Wersja zainstalowana w postaci MAJOR.MINOR.PATCH (albo tekst z pakietu, gdy jest nietypowy).</summary>
    public string InstalledVersionText =>
        AppVersion.TryParse(_installedVersion, out var installed, out _) ? installed.ToString() : _installedVersion;

    public IAppUpdateStateStore Store => _store;

    public async Task<AppUpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        var lookup = await _releases.GetLatestAsync(cancellationToken).ConfigureAwait(false);
        return Decide(_installedVersion, lookup);
    }

    /// <summary>Co pokazać po zapytaniu o najnowsze wydanie.</summary>
    public static AppUpdateCheckResult Decide(string installedVersion, AppUpdateLookup lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        switch (lookup.Status)
        {
            case AppUpdateLookupStatus.NetworkError:
                return new AppUpdateCheckResult(AppUpdateCheckOutcome.Unavailable, "Nie udało się sprawdzić aktualizacji: brak połączenia z GitHub.");
            case AppUpdateLookupStatus.RateLimited:
                return new AppUpdateCheckResult(AppUpdateCheckOutcome.RateLimited, "GitHub chwilowo ogranicza zapytania. Spróbuj ponownie za godzinę.");
            case AppUpdateLookupStatus.NoRelease:
                return new AppUpdateCheckResult(AppUpdateCheckOutcome.NoRelease, "Nie ma jeszcze wydania aplikacji w GitHub Releases.");
            case AppUpdateLookupStatus.InvalidRelease:
                return new AppUpdateCheckResult(AppUpdateCheckOutcome.InvalidRelease, $"Najnowsze wydanie jest niekompletne: {lookup.Detail}");
        }

        var release = lookup.Release!;
        // Wersja z nietypowym numerem (np. ręczny build) traktowana jak najstarsza: wydanie i tak jest nowsze.
        var installed = AppVersion.TryParse(installedVersion, out var parsed, out _) ? parsed : new AppVersion(0, 0, 0);
        return release.Version > installed
            ? new AppUpdateCheckResult(AppUpdateCheckOutcome.Available, $"Dostępna wersja {release.Version}.", release)
            : new AppUpdateCheckResult(AppUpdateCheckOutcome.UpToDate, $"Masz najnowszą wersję ({installed}).");
    }

    /// <summary>
    /// Pobiera i weryfikuje APK, a potem otwiera systemowy instalator. Bez zgody „Instaluj nieznane aplikacje”
    /// otwiera to ustawienie — zweryfikowany plik zostaje, więc po powrocie wystarczy nacisnąć przycisk jeszcze raz.
    /// </summary>
    public async Task<AppUpdateInstallResult> DownloadAndInstallAsync(
        AppUpdateRelease release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        var download = await _downloader.DownloadAsync(release, progress, cancellationToken).ConfigureAwait(false);
        switch (download.Status)
        {
            case AppUpdateDownloadStatus.NetworkError:
                return new AppUpdateInstallResult(AppUpdateInstallOutcome.DownloadFailed, "Pobieranie przerwane: brak połączenia. Spróbuj ponownie.");
            case AppUpdateDownloadStatus.MissingChecksum:
            case AppUpdateDownloadStatus.SizeMismatch:
            case AppUpdateDownloadStatus.ChecksumMismatch:
                return new AppUpdateInstallResult(
                    AppUpdateInstallOutcome.VerificationFailed,
                    "Pobrany plik nie przeszedł weryfikacji sumy SHA-256 i został usunięty. Nic nie zainstalowano.");
        }

        return InstallVerified(download.ApkPath!, release.Version);
    }

    /// <summary>Otwiera instalator dla pliku, który już przeszedł weryfikację (np. po nadaniu zgody na instalację).</summary>
    public AppUpdateInstallResult InstallVerified(string apkPath, AppVersion version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apkPath);
        if (!File.Exists(apkPath))
        {
            return new AppUpdateInstallResult(AppUpdateInstallOutcome.InstallFailed, "Pobrany plik zniknął. Pobierz aktualizację ponownie.");
        }

        try
        {
            return _installer.Install(apkPath) switch
            {
                AppInstallStart.PermissionRequired => new AppUpdateInstallResult(
                    AppUpdateInstallOutcome.PermissionRequired,
                    "Zezwól MusicSync na „Instalowanie nieznanych aplikacji” w otwartym ustawieniu, wróć i naciśnij przycisk jeszcze raz. " +
                    "Aplikacja niczego nie instaluje bez Twojego potwierdzenia.") { ApkPath = apkPath },
                _ => new AppUpdateInstallResult(
                    AppUpdateInstallOutcome.InstallerOpened,
                    $"Potwierdź instalację wersji {version} w oknie systemu.") { ApkPath = apkPath }
            };
        }
        catch (Exception ex)
        {
            return new AppUpdateInstallResult(AppUpdateInstallOutcome.InstallFailed, $"Nie udało się otworzyć instalatora: {ex.Message}");
        }
    }

    /// <summary>Czy przy starcie aplikacji pora sprawdzić aktualizację (włączone i minęła doba).</summary>
    public static bool ShouldCheckOnStartup(AppUpdateState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.CheckOnStartup &&
               (state.LastCheckUtc is not { } last || now - last >= StartupCheckInterval || last > now);
    }

    /// <summary>
    /// Sprawdzenie przy starcie: najwyżej raz dziennie, powiadomienie tylko raz dla danej wersji.
    /// Błąd sieci nie liczy się jako sprawdzenie (spróbuje przy kolejnym starcie); żaden błąd nie wychodzi na zewnątrz.
    /// </summary>
    public async Task<AppUpdateCheckResult?> CheckOnStartupAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        AppUpdateState state;
        try
        {
            state = _store.Load();
        }
        catch (Exception)
        {
            return null;
        }

        if (!ShouldCheckOnStartup(state, now))
        {
            return null;
        }

        AppUpdateCheckResult result;
        try
        {
            result = await CheckAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }

        if (result.Outcome == AppUpdateCheckOutcome.Unavailable)
        {
            return result;
        }

        state = state with { LastCheckUtc = now };
        var version = result.Release?.Version.ToString();
        if (result.Outcome == AppUpdateCheckOutcome.Available &&
            !string.Equals(state.LastNotifiedVersion, version, StringComparison.Ordinal))
        {
            try
            {
                _notifier.NotifyUpdateAvailable(result.Release!.Version);
                state = state with { LastNotifiedVersion = version };
            }
            catch (Exception)
            {
                // Powiadomienie jest dodatkiem; wersja zostanie pokazana w Ustawieniach.
            }
        }

        try
        {
            _store.Save(state);
        }
        catch (Exception)
        {
        }

        return result;
    }
}
