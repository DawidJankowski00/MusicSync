using System.Globalization;
using System.Text.RegularExpressions;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Wersja aplikacji MAJOR.MINOR.PATCH. Tagi wydań mają postać <c>vMAJOR.MINOR.PATCH[-sufiks]</c>
/// (.github/workflows/release.yml); sufiks oznacza wydanie testowe (pre-release), którego aplikacja nie proponuje.
/// </summary>
public readonly record struct AppVersion(int Major, int Minor, int Patch) : IComparable<AppVersion>
{
    private static readonly Regex TagPattern = new(
        @"^v?(?<major>\d{1,9})\.(?<minor>\d{1,9})(\.(?<patch>\d{1,9}))?(?<suffix>-[0-9A-Za-z.-]+)?$",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

    /// <summary>
    /// Tag albo wersja wyświetlana (<c>v1.2.3</c>, <c>1.2.3</c>, <c>1.0</c> z lokalnego builda = 1.0.0).
    /// <paramref name="isPrerelease"/> jest <c>true</c> dla sufiksu (<c>v1.2.0-rc1</c>).
    /// </summary>
    public static bool TryParse(string? text, out AppVersion version, out bool isPrerelease)
    {
        version = default;
        isPrerelease = false;
        var match = TagPattern.Match(text?.Trim() ?? string.Empty);
        if (!match.Success)
        {
            return false;
        }

        version = new AppVersion(
            int.Parse(match.Groups["major"].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups["minor"].Value, CultureInfo.InvariantCulture),
            match.Groups["patch"].Success ? int.Parse(match.Groups["patch"].Value, CultureInfo.InvariantCulture) : 0);
        isPrerelease = match.Groups["suffix"].Success;
        return true;
    }

    public int CompareTo(AppVersion other)
    {
        var major = Major.CompareTo(other.Major);
        if (major != 0)
        {
            return major;
        }

        var minor = Minor.CompareTo(other.Minor);
        return minor != 0 ? minor : Patch.CompareTo(other.Patch);
    }

    public static bool operator >(AppVersion left, AppVersion right) => left.CompareTo(right) > 0;

    public static bool operator <(AppVersion left, AppVersion right) => left.CompareTo(right) < 0;

    public static bool operator >=(AppVersion left, AppVersion right) => left.CompareTo(right) >= 0;

    public static bool operator <=(AppVersion left, AppVersion right) => left.CompareTo(right) <= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}
