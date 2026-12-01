using System.Text.Json;
using System.Text.Json.Serialization;

namespace MusicSync.Shared;

/// <summary>
/// Wspólne ustawienia JSON kontraktu REST, używane zarówno przez serwer PC, jak i aplikację mobilną:
/// nazwy pól w camelCase, enumy jako tekst camelCase, czytanie bez rozróżniania wielkości liter i nulli.
/// </summary>
public static class MusicSyncJson
{
    /// <summary>
    /// Ustawienia do serializacji kontraktu. Utwórz je raz i traktuj jako tylko do odczytu –
    /// <see cref="JsonSerializerOptions"/> nie jest bezpieczne dla równoległej modyfikacji.
    /// </summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    /// <summary>
    /// Nowa kopia ustawień dla konsumentów, którzy muszą mieć własną instancję (np. ASP.NET Core
    /// przy konfiguracji JSON w MVC, gdzie opcje są zamrażane).
    /// </summary>
    public static JsonSerializerOptions CreateOptions() => new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };
}
