using System.Text.Json.Serialization;

namespace MusicSync.Shared;

/// <summary>Stan zadania pobierania playlisty na serwerze PC.</summary>
[JsonConverter(typeof(CamelCaseEnumConverter<JobStatus>))]
public enum JobStatus
{
    /// <summary>Zadanie czeka w kolejce.</summary>
    Queued,

    /// <summary>Trwa pobieranie plików.</summary>
    Running,

    /// <summary>Wszystkie utwory zostały pobrane.</summary>
    Completed,

    /// <summary>Pobrano część utworów, reszta się nie udała.</summary>
    PartiallyCompleted,

    /// <summary>Pobieranie nie udało się.</summary>
    Failed,
}
