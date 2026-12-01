using System.Diagnostics.CodeAnalysis;

namespace MusicSync.PcServer.Endpoints;

/// <summary>
/// Chroni endpoint pobierania plików przed wyjściem poza katalog roboczy zadania (path traversal).
/// </summary>
public static class JobsPathGuard
{
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    public static bool IsSafeFileName(string? requestedFileName)
    {
        if (string.IsNullOrWhiteSpace(requestedFileName))
        {
            return false;
        }

        if (requestedFileName is "." or "..")
        {
            return false;
        }

        if (requestedFileName.Contains('/') ||
            requestedFileName.Contains('\\') ||
            requestedFileName.Contains('\0') ||
            requestedFileName.Contains(':'))
        {
            return false;
        }

        if (requestedFileName.Contains("%2f", StringComparison.OrdinalIgnoreCase) ||
            requestedFileName.Contains("%5c", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (requestedFileName.IndexOfAny(InvalidFileNameChars) >= 0)
        {
            return false;
        }

        return string.Equals(Path.GetFileName(requestedFileName), requestedFileName, StringComparison.Ordinal);
    }

    public static bool TryResolveSafeFilePath(
        string jobWorkingDirectory,
        string requestedFileName,
        [NotNullWhen(true)] out string? fullPath)
    {
        fullPath = null;
        if (string.IsNullOrWhiteSpace(jobWorkingDirectory) || !IsSafeFileName(requestedFileName))
        {
            return false;
        }

        var rootFull = Path.GetFullPath(jobWorkingDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootPrefix = rootFull + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(rootFull, requestedFileName));

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!candidate.StartsWith(rootPrefix, comparison))
        {
            return false;
        }

        if (!string.Equals(Path.GetDirectoryName(candidate), rootFull, comparison))
        {
            return false;
        }

        fullPath = candidate;
        return true;
    }
}
