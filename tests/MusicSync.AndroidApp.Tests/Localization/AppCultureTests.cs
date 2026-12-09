using System.Globalization;
using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;

namespace MusicSync.AndroidApp.Tests.Localization;

public sealed class AppCultureTests
{
    [Theory]
    [InlineData("pl-PL", "pl")]
    [InlineData("pl", "pl")]
    [InlineData("en-US", "en")]
    [InlineData("en-GB", "en")]
    [InlineData("de-DE", "en")]
    [InlineData("uk-UA", "en")]
    [InlineData("", "en")]
    public void Polish_system_gets_Polish_and_every_other_language_gets_English(string system, string expected)
    {
        Assert.Equal(expected, AppCulture.Select(CultureInfo.GetCultureInfo(system)).Name);
    }

    [Theory]
    [InlineData("en-US", "Settings")]
    [InlineData("pl-PL", "Ustawienia")]
    [InlineData("de-DE", "Settings")]
    public void Resource_texts_follow_the_ui_language(string culture, string expected)
    {
        using var language = new UiCultureScope(culture);

        Assert.Equal(expected, Common.TabSettings);
    }
}

[Collection(ProcessCultureCollection.Name)]
public sealed class AppCultureApplyTests
{
    [Theory]
    [InlineData("pl-PL", "Ustawienia")]
    [InlineData("de-DE", "Settings")]
    public void Apply_sets_the_language_for_threads_started_later(string system, string expected)
    {
        try
        {
            AppCulture.Apply(CultureInfo.GetCultureInfo(system));

            string? seenOnNewThread = null;
            var thread = new Thread(() => seenOnNewThread = Common.TabSettings);
            thread.Start();
            thread.Join();

            Assert.Equal(expected, seenOnNewThread);
        }
        finally
        {
            TestCulture.UseEnglish();
        }
    }
}
