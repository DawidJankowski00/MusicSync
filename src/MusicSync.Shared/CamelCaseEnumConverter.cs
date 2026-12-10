using System.Text.Json;
using System.Text.Json.Serialization;

namespace MusicSync.Shared;

/// <summary>
/// Writes enums as camelCase text (e.g. <c>spotifyDirect</c>) and rejects numeric values,
/// so the JSON contract is readable and unambiguous also for a receiver that does not use
/// <see cref="MusicSyncJson.Options"/>. Names are read case-insensitively.
/// </summary>
/// <typeparam name="TEnum">Enum type of the contract.</typeparam>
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
            throw new JsonException($"Unknown {typeof(TEnum).Name} value: \"{name}\".");
        }

        return value;
    }

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
    {
        if (!Enum.IsDefined(value))
        {
            throw new JsonException($"Value {value} is not defined in {typeof(TEnum).Name}.");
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
