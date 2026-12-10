using MusicSync.PcServer.Configuration;
using MusicSync.PcTray.Resources;

namespace MusicSync.PcTray.ViewModels;

/// <summary>
/// Formats random access keys in 4-character groups (easier to type on a phone)
/// and validates keys entered manually in the configuration window.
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

    /// <summary>Returns a localized validation error message, or null when valid.</summary>
    public static string? Validate(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return TrayStrings.Get("ApiKey_EmptyError");
        }

        var trimmed = key.Trim();
        foreach (var ch in trimmed)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                return TrayStrings.Get("ApiKey_WhitespaceError");
            }
        }

        return null;
    }
}
