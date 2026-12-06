namespace MusicSync.AndroidApp.Services.Player;

/// <summary>
/// Źródło aktualnej biblioteki odtwarzacza dla widoków. Każde wywołanie czyta bieżący stan indeksu i plików,
/// więc ekrany odświeżają się po aktualizacji playlist bez dodatkowych powiadomień.
/// </summary>
public interface IPlayerLibraryProvider
{
    Task<PlayerLibrary> LoadAsync(CancellationToken cancellationToken = default);
}

/// <summary>Dostawca biblioteki oparty na delegacie (na Androidzie: indeks + MediaStore, w testach: atrapa).</summary>
public sealed class DelegatePlayerLibraryProvider : IPlayerLibraryProvider
{
    private readonly Func<CancellationToken, Task<PlayerLibrary>> _load;

    public DelegatePlayerLibraryProvider(Func<CancellationToken, Task<PlayerLibrary>> load)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
    }

    public Task<PlayerLibrary> LoadAsync(CancellationToken cancellationToken = default) => _load(cancellationToken);
}
