using System.Text.RegularExpressions;

namespace MusicSync.AndroidApp.Tests.Lifecycle;

/// <summary>
/// Leaving the app with Back destroys the window and the services of its MAUI scope. A page registered as a
/// singleton outlives them, and the next start reuses it with a disposed IServiceProvider (ObjectDisposedException
/// in Shell navigation, MS-87). Pages must therefore be transient; their state lives in singleton view models.
/// </summary>
public sealed partial class PageLifetimeTests
{
    [Fact]
    public void No_page_is_registered_as_a_singleton()
    {
        var source = File.ReadAllText(MauiProgramPath());

        var singletonPages = SingletonPageRegistration().Matches(source).Select(m => m.Groups["page"].Value).ToList();

        Assert.True(singletonPages.Count == 0, "Pages registered as singletons: " + string.Join(", ", singletonPages));
        Assert.Matches(@"AddTransient<MusicSync\.AndroidApp\.Views\.PlayerPage>", source);
        Assert.Matches(@"AddTransient<MainPage>", source);
    }

    private static string MauiProgramPath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "MusicSync.AndroidApp", "MauiProgram.cs");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("src/MusicSync.AndroidApp/MauiProgram.cs was not found above the test output folder.");
    }

    [GeneratedRegex(@"AddSingleton<(?<page>[\w.]*Page)>")]
    private static partial Regex SingletonPageRegistration();
}
