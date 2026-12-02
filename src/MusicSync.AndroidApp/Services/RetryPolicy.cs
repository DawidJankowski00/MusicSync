namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Ponawianie pobierania pliku z serwera PC: wykładniczy odstęp (1 s, 2 s, 4 s, …, z górnym limitem)
/// i limit prób. Ponawiane są tylko błędy, które mogą minąć same: zerwane połączenie lub limit czasu,
/// błąd 5xx serwera i niezgodna suma SHA-256 (wtedy plik pobiera się od zera). Brak pliku na serwerze,
/// zły klucz albo niepoprawna konfiguracja kończą próby od razu.
/// </summary>
public sealed class RetryPolicy
{
    /// <summary>Łączna liczba prób (pierwsza + ponowienia); co najmniej 1.</summary>
    public int MaxAttempts { get; init; } = 5;

    /// <summary>Odstęp przed pierwszym ponowieniem.</summary>
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Mnożnik odstępu przy każdym kolejnym ponowieniu.</summary>
    public double Multiplier { get; init; } = 2.0;

    /// <summary>Górny limit pojedynczego odstępu.</summary>
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Odstęp przed ponowieniem po nieudanej próbie numer <paramref name="failedAttempt"/> (od 1).</summary>
    public TimeSpan GetDelay(int failedAttempt)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(failedAttempt, 1);

        var factor = Math.Pow(Math.Max(1.0, Multiplier), failedAttempt - 1);
        var ticks = InitialDelay.Ticks * factor;
        return ticks >= MaxDelay.Ticks ? MaxDelay : TimeSpan.FromTicks((long)ticks);
    }

    /// <summary>Czy po tym błędzie warto spróbować jeszcze raz.</summary>
    public static bool IsTransient(Exception exception) =>
        exception is SyncApiException
        {
            Kind: SyncApiErrorKind.NetworkError or SyncApiErrorKind.ServerError or SyncApiErrorKind.ChecksumMismatch
        };
}
