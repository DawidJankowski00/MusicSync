using MusicSync.PcServer.Configuration;

namespace MusicSync.PcTray.ViewModels;

/// <summary>
/// Formatuje losowy klucz dostępu w grupy po 4 znaki (łatwiejszy do przepisania na telefon)
/// i sprawdza poprawność klucza wpisanego ręcznie w oknie konfiguracji.
/// </summary>
public static class GroupedApiKey
{
    public const int GroupSize = 4;

    public const int GroupCount = 6;

    public static string Generate()
    {
        var raw = ApiKeyGenerator.Generate(GroupSize * GroupCount);
        return FormatGrouped(raw);
    }

    public static string FormatGrouped(string raw)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(raw);
        if (raw.Length <= GroupSize)
        {
            return raw;
        }

        var parts = new List<string>((raw.Length + GroupSize - 1) / GroupSize);
        for (var i = 0; i < raw.Length; i += GroupSize)
        {
            var len = Math.Min(GroupSize, raw.Length - i);
            parts.Add(raw.Substring(i, len));
        }

        return string.Join('-', parts);
    }

    /// <summary>Zwraca czytelny komunikat błędu po polsku albo null, gdy klucz jest poprawny.</summary>
    public static string? Validate(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return "Klucz dostępu nie może być pusty. Kliknij „Generuj nowy”, aby go utworzyć.";
        }

        var trimmed = key.Trim();
        foreach (var ch in trimmed)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                return "Klucz dostępu nie może zawierać spacji ani znaków specjalnych.";
            }
        }

        return null;
    }
}
