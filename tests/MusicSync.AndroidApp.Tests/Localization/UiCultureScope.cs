using System.Globalization;

namespace MusicSync.AndroidApp.Tests.Localization;

/// <summary>
/// Runs part of a test in a given UI language and restores the previous one. CurrentUICulture flows with the
/// async context, so the switch does not leak into tests running in parallel.
/// </summary>
public sealed class UiCultureScope : IDisposable
{
    private readonly CultureInfo _previous = CultureInfo.CurrentUICulture;

    public UiCultureScope(string culture) => CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);

    public void Dispose() => CultureInfo.CurrentUICulture = _previous;
}
