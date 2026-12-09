using System.Security.Cryptography;

namespace MusicSync.PcServer.Configuration;

/// <summary>
/// Kryptograficznie losowy generator klucza API o czytelnej reprezentacji (bez mylących znaków 0/O, 1/l/I).
/// </summary>
public static class ApiKeyGenerator
{
    public const int DefaultLength = 24;

    /// <summary>Alfabet 32 jednoznacznych wielkich liter i cyfr (bez <c>0</c>, <c>O</c>, <c>1</c>, <c>l</c>, <c>I</c>).</summary>
    public const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string Generate(int length = DefaultLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);

        return string.Create(length, Alphabet, static (span, chars) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = chars[RandomNumberGenerator.GetInt32(chars.Length)];
            }
        });
    }
}
