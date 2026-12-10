using System.Globalization;
using System.Runtime.CompilerServices;

namespace MusicSync.PcServer.Tests.Localization;

/// <summary>
/// Every test sees the server's texts for the phone in English (the neutral language), whatever the
/// language of the machine that runs the tests. A test that needs Polish sends <c>Accept-Language: pl</c>
/// or uses <c>ServerCulture.Use</c>.
/// </summary>
internal static class TestCulture
{
    public static readonly CultureInfo Default = CultureInfo.GetCultureInfo("en-US");

#pragma warning disable CA2255 // A module initializer is the only hook that runs before any test class.
    [ModuleInitializer]
    internal static void UseEnglish()
#pragma warning restore CA2255
    {
        CultureInfo.DefaultThreadCurrentUICulture = Default;
        CultureInfo.CurrentUICulture = Default;
    }
}
