namespace MusicSync.AndroidApp.Services;

/// <summary>Result of comparing the downloaded APK's signing certificates with the installed package.</summary>
public enum ApkSignatureMatch
{
    Matches,
    Mismatch,
    Unreadable
}

/// <summary>Reads SHA-256 certificate digests for the installed app and a downloaded APK.</summary>
public interface IAppSignatureReader
{
    IReadOnlyList<string> GetInstalledSignerDigests();

    IReadOnlyList<string> GetApkSignerDigests(string apkPath);
}

/// <summary>Pure comparison helpers for APK signing certificates.</summary>
public static class AppSignatureVerifier
{
    /// <summary>
    /// Compares signer digest sets case-insensitively. Returns <see cref="ApkSignatureMatch.Unreadable"/>
    /// when either side has no readable digests so Android's installer remains the fallback.
    /// </summary>
    public static ApkSignatureMatch Compare(
        IReadOnlyCollection<string>? installedDigests,
        IReadOnlyCollection<string>? apkDigests)
    {
        var installed = Normalize(installedDigests);
        var apk = Normalize(apkDigests);
        if (installed.Count == 0 || apk.Count == 0)
        {
            return ApkSignatureMatch.Unreadable;
        }

        return installed.Overlaps(apk)
            ? ApkSignatureMatch.Matches
            : ApkSignatureMatch.Mismatch;
    }

    public static ApkSignatureMatch Verify(IAppSignatureReader reader, string apkPath)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrWhiteSpace(apkPath);

        try
        {
            return Compare(reader.GetInstalledSignerDigests(), reader.GetApkSignerDigests(apkPath));
        }
        catch (Exception)
        {
            return ApkSignatureMatch.Unreadable;
        }
    }

    private static HashSet<string> Normalize(IReadOnlyCollection<string>? digests)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (digests is null)
        {
            return set;
        }

        foreach (var digest in digests)
        {
            var trimmed = digest?.Trim();
            if (!string.IsNullOrEmpty(trimmed))
            {
                set.Add(trimmed);
            }
        }

        return set;
    }
}

/// <summary>Normalized terminal outcomes emitted by Android's PackageInstaller session.</summary>
public enum AppInstallSessionStatus
{
    Success,
    Aborted,
    Conflict,
    Incompatible,
    Storage,
    Invalid,
    Blocked,
    Failed
}

public sealed record AppInstallSessionOutcome(AppInstallSessionStatus Status, string? Detail = null);
