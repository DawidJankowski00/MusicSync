namespace MusicSync.PcTray.Hosting;

/// <summary>
/// Pilnuje, żeby w sesji użytkownika działała jedna kopia programu (dwie kopie walczyłyby o ten sam port).
/// Druga kopia nie startuje serwera, tylko daje znać pierwszej (zdarzenie systemowe), a pierwsza pokazuje się użytkownikowi.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    /// <summary>„Local\” = jedna kopia na zalogowanego użytkownika (inni użytkownicy PC mają własne).</summary>
    public const string DefaultName = @"Local\MusicSync.PcTray";

    private readonly string _name;
    private Mutex? _mutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _registration;
    private bool _owned;
    private bool _disposed;

    public SingleInstanceGuard(string name = DefaultName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _name = name;
    }

    private string ActivateEventName => _name + ".Activate";

    /// <summary>True, gdy to pierwsza kopia programu; false, gdy inna już działa.</summary>
    public bool TryAcquire()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _mutex ??= new Mutex(initiallyOwned: false, _name);
        try
        {
            _owned = _mutex.WaitOne(TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            // Poprzednia kopia padła bez zwolnienia: przejmujemy.
            _owned = true;
        }

        return _owned;
    }

    /// <summary>Pierwsza kopia: wywołuje <paramref name="onActivate"/>, gdy druga kopia poprosi o pokazanie się.</summary>
    public void StartListening(Action onActivate)
    {
        ArgumentNullException.ThrowIfNull(onActivate);
        _activateEvent ??= new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _registration = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            (_, _) => onActivate(),
            state: null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    /// <summary>Druga kopia: prosi działającą kopię o pokazanie się. False, gdy nikt nie słucha.</summary>
    public bool SignalExisting()
    {
        if (!EventWaitHandle.TryOpenExisting(ActivateEventName, out var existing))
        {
            return false;
        }

        using (existing)
        {
            return existing.Set();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _registration?.Unregister(null);
        _activateEvent?.Dispose();
        if (_mutex is not null)
        {
            if (_owned)
            {
                try
                {
                    _mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // Mutex należy do innego wątku (zwalnia go system przy końcu procesu).
                }
            }

            _mutex.Dispose();
        }
    }
}
