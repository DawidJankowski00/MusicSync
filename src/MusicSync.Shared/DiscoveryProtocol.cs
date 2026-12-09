using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MusicSync.Shared;

/// <summary>
/// Odpowiedź serwera PC na zapytanie wyszukujące (UDP) — wyłącznie dane potrzebne telefonowi,
/// żeby zbudować adres serwera. Nie zawiera klucza API ani innych sekretów.
/// </summary>
/// <param name="MachineName">Nazwa komputera, np. <c>DESKTOP-ABC</c>.</param>
/// <param name="HttpPort">Port HTTP serwera (REST API).</param>
/// <param name="ServerVersion">Wersja serwera PC.</param>
public sealed record DiscoveryResponse(string MachineName, int HttpPort, string ServerVersion);

/// <summary>
/// Protokół wyszukiwania serwera w sieci lokalnej: telefon wysyła datagram UDP
/// <c>MUSICSYNC-DISCOVER &lt;wersja&gt;</c> (broadcast lub unicast), serwer odpowiada JSON-em
/// <see cref="DiscoveryResponse"/> do nadawcy. Zapytanie nie wymaga klucza API.
/// </summary>
public static class DiscoveryProtocol
{
    /// <summary>Domyślny port UDP nasłuchu serwera.</summary>
    public const int DefaultPort = 5223;

    /// <summary>Stały znacznik, po którym serwer rozpoznaje zapytanie MusicSync.</summary>
    public const string QueryMarker = "MUSICSYNC-DISCOVER";

    /// <summary>Wersja protokołu zapytania.</summary>
    public const int ProtocolVersion = 1;

    /// <summary>Datagramy dłuższe niż tyle bajtów są ignorowane (poprawne zapytanie ma kilkadziesiąt).</summary>
    public const int MaxQueryBytes = 64;

    public static byte[] BuildQuery() =>
        Encoding.ASCII.GetBytes($"{QueryMarker} {ProtocolVersion.ToString(CultureInfo.InvariantCulture)}");

    /// <summary>
    /// <c>true</c> tylko dla dokładnie <c>MUSICSYNC-DISCOVER &lt;obsługiwana wersja&gt;</c>;
    /// każdy inny, za długi albo pusty pakiet jest odrzucany.
    /// </summary>
    public static bool IsValidQuery(ReadOnlySpan<byte> datagram)
    {
        if (datagram.IsEmpty || datagram.Length > MaxQueryBytes)
        {
            return false;
        }

        foreach (var b in datagram)
        {
            if (b is < 0x20 or > 0x7E)
            {
                return false;
            }
        }

        var text = Encoding.ASCII.GetString(datagram);
        var prefix = QueryMarker + " ";
        if (!text.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        return int.TryParse(text.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            && version == ProtocolVersion;
    }

    public static byte[] SerializeResponse(DiscoveryResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return JsonSerializer.SerializeToUtf8Bytes(response, MusicSyncJson.Options);
    }

    public static DiscoveryResponse? TryParseResponse(ReadOnlySpan<byte> datagram)
    {
        try
        {
            var response = JsonSerializer.Deserialize<DiscoveryResponse>(datagram, MusicSyncJson.Options);
            return response is { HttpPort: > 0 and <= 65535 } && !string.IsNullOrWhiteSpace(response.MachineName)
                ? response
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
