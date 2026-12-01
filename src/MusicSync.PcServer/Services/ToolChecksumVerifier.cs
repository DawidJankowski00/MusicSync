using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Parsuje pliki sum kontrolnych SHA-256 i weryfikuje pobrane pliki w stałym czasie.
/// </summary>
public static partial class ToolChecksumVerifier
{
    [GeneratedRegex(@"^([0-9a-fA-F]{64})\s+\*?(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ChecksumLineRegex();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Hex64Regex();

    public static string ParseExpectedSha256(string checksumsContent, string assetName)
    {
        ArgumentNullException.ThrowIfNull(checksumsContent);
        ArgumentException.ThrowIfNullOrWhiteSpace(assetName);

        var normalizedTarget = NormalizeEntryName(assetName);
        var lines = checksumsContent.Split(["\r\n", "\n"], StringSplitOptions.None);

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var match = ChecksumLineRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            var hash = match.Groups[1].Value.ToLowerInvariant();
            var entry = NormalizeEntryName(match.Groups[2].Value.Trim());
            var entryFileName = Path.GetFileName(entry);

            if (string.Equals(entry, normalizedTarget, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(entryFileName, normalizedTarget, StringComparison.OrdinalIgnoreCase))
            {
                return hash;
            }
        }

        throw new InvalidDataException($"Checksum entry for '{assetName}' was not found.");
    }

    public static async Task<string> ComputeSha256HexAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        await using var stream = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    public static async Task VerifyFileAsync(
        string filePath,
        string expectedSha256,
        string assetName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(assetName);

        if (string.IsNullOrWhiteSpace(expectedSha256) || !Hex64Regex().IsMatch(expectedSha256.Trim()))
        {
            throw new InvalidDataException($"Invalid SHA-256 checksum format for '{assetName}'.");
        }

        var normalizedExpected = expectedSha256.Trim().ToLowerInvariant();
        var actual = await ComputeSha256HexAsync(filePath, cancellationToken).ConfigureAwait(false);

        var expectedBytes = Encoding.ASCII.GetBytes(normalizedExpected);
        var actualBytes = Encoding.ASCII.GetBytes(actual);

        if (!CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
        {
            throw new ToolChecksumMismatchException(assetName, normalizedExpected, actual);
        }
    }

    private static string NormalizeEntryName(string value)
    {
        var normalized = value.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        return normalized;
    }
}
