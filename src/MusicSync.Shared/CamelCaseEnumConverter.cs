using System.Text.Json;
using System.Text.Json.Serialization;

namespace MusicSync.Shared;

/// <summary>
/// Zapisuje enumy jako tekst w notacji camelCase (np. <c>spotifyDirect</c>) i odrzuca wartości liczbowe,
/// dzięki czemu kontrakt JSON jest czytelny i jednoznaczny także dla odbiorcy, który nie użyje
/// <see cref="MusicSyncJson.Options"/>. Nazwy czyta bez rozróżniania wielkości liter.
/// </summary>
/// <typeparam name="TEnum">Typ enuma z kontraktu.</typeparam>
public sealed class CamelCaseEnumConverter<TEnum> : JsonConverter<TEnum>
    where TEnum : struct, Enum
{
    private static readonly Dictionary<string, TEnum> ByName = CreateByName();

    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException(
                $"Oczekiwano tekstowej nazwy {typeof(TEnum).Name}, otrzymano {reader.TokenType}.");
        }

        var name = reader.GetString();
        if (name is null || !ByName.TryGetValue(name, out var value))
        {
            throw new JsonException($"Nieznana wartość {typeof(TEnum).Name}: \"{name}\".");
        }

        return value;
    }

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
    {
        if (!Enum.IsDefined(value))
        {
            throw new JsonException($"Wartość {value} nie jest zdefiniowana w {typeof(TEnum).Name}.");
        }

        writer.WriteStringValue(ToCamelCase(value.ToString()));
    }

    private static Dictionary<string, TEnum> CreateByName()
    {
        var byName = new Dictionary<string, TEnum>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in Enum.GetValues<TEnum>())
        {
            byName.Add(ToCamelCase(value.ToString()), value);
        }

        return byName;
    }

    private static string ToCamelCase(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);
}
