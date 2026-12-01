using System.Text.Json;
using System.Text.Json.Serialization;

namespace MusicSync.Shared;

/// <summary>
/// Rejestruje <see cref="CamelCaseEnumConverter{TEnum}"/> dla każdego enuma w kontrakcie, dzięki czemu
/// <see cref="MusicSyncJson.Options"/> stosują dokładnie te same zasady co atrybut na enumie: tekst
/// camelCase, bez wartości liczbowych i bez list typu <c>"spotDl, spotifyDirect"</c>
/// (wbudowany <see cref="JsonStringEnumConverter"/> przyjmuje takie listy i po cichu wybiera inną wartość).
/// </summary>
internal sealed class CamelCaseEnumConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(
            typeof(CamelCaseEnumConverter<>).MakeGenericType(typeToConvert))!;
}
