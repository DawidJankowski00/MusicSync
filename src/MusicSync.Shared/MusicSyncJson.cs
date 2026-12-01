using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace MusicSync.Shared;

/// <summary>
/// Wspólne ustawienia JSON kontraktu REST, używane zarówno przez serwer PC, jak i aplikację mobilną:
/// nazwy pól w camelCase, enumy jako tekst camelCase (te same zasady co atrybut na enumie),
/// czytanie bez rozróżniania wielkości liter oraz odrzucanie brakujących lub nullowych pól wymaganych.
/// </summary>
public static class MusicSyncJson
{
    /// <summary>
    /// Ustawienia do serializacji kontraktu. Są zamrożone przy tworzeniu, więc nikt nie zmieni
    /// kontraktu przez pomyłkę; własną, modyfikowalną kopię daje <see cref="CreateOptions"/>.
    /// </summary>
    public static JsonSerializerOptions Options { get; } = CreateReadOnlyOptions();

    /// <summary>
    /// Nowa, modyfikowalna kopia ustawień – dla konsumentów, którzy muszą je dostosować przed użyciem
    /// (np. ASP.NET Core przy konfiguracji JSON w MVC).
    /// </summary>
    public static JsonSerializerOptions CreateOptions() => new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        Converters = { new CamelCaseEnumConverterFactory() },
    };

    /// <summary>Nowa kopia ustawień zamrożona od razu – do przekazania konsumentowi, który nie może ich zmieniać.</summary>
    public static JsonSerializerOptions CreateReadOnlyOptions()
    {
        var options = CreateOptions();
        options.MakeReadOnly();
        return options;
    }
}
