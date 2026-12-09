using System.Globalization;
using System.Runtime.CompilerServices;

namespace MusicSync.AndroidApp.Tests.Localization;

/// <summary>
/// Every test sees the app's texts in English (the neutral language), whatever the language of the machine
/// that runs the tests. A test that needs Polish switches with <see cref="UiCultureScope"/>.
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

/// <summary>
/// Tests that change the process-wide default UI language (<c>AppCulture.Apply</c>) run alone,
/// after the parallel tests, so they cannot switch the language under another test.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessCultureCollection
{
    public const string Name = "Process-wide UI culture";
}
