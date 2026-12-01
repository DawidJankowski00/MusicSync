namespace MusicSync.Shared;

/// <summary>Odpowiedź z podglądem postępu zadania (GET /api/jobs/{id}).</summary>
/// <param name="JobId">Identyfikator zadania nadany przez serwer PC.</param>
/// <param name="Status">Bieżący stan zadania.</param>
/// <param name="TotalFiles">Liczba utworów w zleconej playliście.</param>
/// <param name="ReadyFiles">Liczba utworów gotowych do pobrania.</param>
/// <param name="LastMessage">Ostatnia linia logu pobierania, pokazywana w aplikacji.</param>
/// <param name="Files">Gotowe pliki; lista jest pusta, dopóki nic nie zostało pobrane.</param>
public sealed record JobStatusResponse(
    Guid JobId,
    JobStatus Status,
    int TotalFiles,
    int ReadyFiles,
    string LastMessage,
    List<TrackFileDto> Files);
