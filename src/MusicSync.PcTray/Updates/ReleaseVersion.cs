using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace MusicSync.PcTray.Updates;

/// <summary>
/// Version MAJOR.MINOR.PATCH of the PC server app. Release tags look like <c>vMAJOR.MINOR.PATCH[-suffix]</c>
/// (.github/workflows/release.yml); a suffix marks a pre-release, which is never offered as an update.
/// Same rules as the phone's <c>AppVersion</c>.
/// </summary>
public readonly record struct ReleaseVersion(int Major, int Minor, int Patch) : IComparable<ReleaseVersion>
{
    private static readonly Regex TagPattern = new(
        @"^v?(?<major>\d{1,9})\.(?<minor>\d{1,9})(\.(?<patch>\d{1,9}))?(?<suffix>-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

    /// <summary>The version of a local build: <c>build-installer.ps1</c> without a tag stamps 0.0.0.</summary>
    public static ReleaseVersion Development { get; } = new(0, 0, 0);

    /// <summary>
    /// A tag or a version (<c>v1.2.3</c>, <c>1.2.3</c>, <c>1.2</c> = 1.2.0, <c>1.2.3+abc</c> with build metadata).
    /// <paramref name="isPrerelease"/> is <c>true</c> for a suffix (<c>v1.2.0-rc1</c>).
    /// </summary>
    public static bool TryParse(string? text, out ReleaseVersion version, out bool isPrerelease)
    {
        version = default;
        isPrerelease = false;
        var match = TagPattern.Match(text?.Trim() ?? string.Empty);
        if (!match.Success)
        {
            return false;
        }

        version = new ReleaseVersion(
            int.Parse(match.Groups["major"].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups["minor"].Value, CultureInfo.InvariantCulture),
            match.Groups["patch"].Success ? int.Parse(match.Groups["patch"].Value, CultureInfo.InvariantCulture) : 0);
        isPrerelease = match.Groups["suffix"].Success;
        return true;
    }

    /// <summary>
    /// The version of the running app: <see cref="AssemblyInformationalVersionAttribute"/> (stamped by
    /// <c>build-installer.ps1</c> from the tag), else the assembly version. Unreadable → <see cref="Development"/>.
    /// </summary>
    public static ReleaseVersion FromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (TryParse(informational, out var fromInformational, out _))
        {
            return fromInformational;
        }

        var assemblyVersion = assembly.GetName().Version;
        return assemblyVersion is null
            ? Development
            : new ReleaseVersion(assemblyVersion.Major, assemblyVersion.Minor, Math.Max(0, assemblyVersion.Build));
    }

    public bool IsDevelopment => this == Development;

    public int CompareTo(ReleaseVersion other)
    {
        var major = Major.CompareTo(other.Major);
        if (major != 0)
        {
            return major;
        }

        var minor = Minor.CompareTo(other.Minor);
        return minor != 0 ? minor : Patch.CompareTo(other.Patch);
    }

    public static bool operator >(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) > 0;

    public static bool operator <(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) < 0;

    public static bool operator >=(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) >= 0;

    public static bool operator <=(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) <= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}
