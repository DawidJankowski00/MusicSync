using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Resources;
using System.Text.RegularExpressions;
using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;

namespace MusicSync.AndroidApp.Tests.Localization;

/// <summary>
/// Every text area in Resources/Strings (Common, Settings, and the ones added later) has a Polish translation
/// for every English key, with the same placeholders, and no empty text in either language.
/// </summary>
public sealed partial class ResourceCompletenessTests
{
    public static TheoryData<string> Areas()
    {
        var data = new TheoryData<string>();
        foreach (var type in ResourceAreas())
        {
            data.Add(type.Name);
        }

        return data;
    }

    [Fact]
    public void The_known_areas_are_found()
    {
        var names = ResourceAreas().Select(t => t.Name).ToArray();

        Assert.Contains(nameof(Common), names);
        Assert.Contains(nameof(Settings), names);
        Assert.Contains(nameof(SettingsUpdate), names);
        Assert.Contains(nameof(Sync), names);
        Assert.Contains(nameof(Player), names);
    }

    [Theory]
    [MemberData(nameof(Areas))]
    public void Every_english_text_has_a_polish_translation_with_the_same_placeholders(string area)
    {
        var manager = ManagerOf(area);
        var english = Texts(manager, AppCulture.English, neutral: true);
        var polish = Texts(manager, AppCulture.Polish, neutral: false);

        Assert.NotEmpty(english);
        Assert.Empty(english.Keys.Except(polish.Keys).Select(k => $"{area}.{k}: missing in {area}.pl.resx"));
        Assert.Empty(polish.Keys.Except(english.Keys).Select(k => $"{area}.{k}: only in {area}.pl.resx"));

        foreach (var (key, text) in english)
        {
            Assert.False(string.IsNullOrWhiteSpace(text), $"{area}.{key} is empty in English.");
            Assert.False(string.IsNullOrWhiteSpace(polish[key]), $"{area}.{key} is empty in Polish.");
            Assert.True(
                Placeholders(text).SetEquals(Placeholders(polish[key])),
                $"{area}.{key}: placeholders differ between English and Polish.");
        }
    }

    [Theory]
    [MemberData(nameof(Areas))]
    public void English_texts_are_not_left_in_polish(string area)
    {
        var english = Texts(ManagerOf(area), AppCulture.English, neutral: true);

        Assert.Empty(english
            .Where(pair => PolishLetter().IsMatch(pair.Value))
            .Select(pair => $"{area}.{pair.Key}: {pair.Value}"));
    }

    private static IEnumerable<Type> ResourceAreas() =>
        typeof(Common).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(Common).Namespace &&
                        t.GetProperty("ResourceManager", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static) is not null)
            .OrderBy(t => t.Name, StringComparer.Ordinal);

    private static ResourceManager ManagerOf(string area)
    {
        var type = ResourceAreas().Single(t => t.Name == area);
        var property = type.GetProperty("ResourceManager", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!;
        return (ResourceManager)property.GetValue(null)!;
    }

    private static Dictionary<string, string> Texts(ResourceManager manager, CultureInfo culture, bool neutral)
    {
        // createIfNotExists: true loads the satellite; tryParents: false so a missing Polish key is not
        // silently filled from the English (neutral) set.
        var set = neutral
            ? manager.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)
            : manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false);
        Assert.NotNull(set);

        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in set!)
        {
            texts[(string)entry.Key] = entry.Value as string ?? string.Empty;
        }

        return texts;
    }

    private static HashSet<string> Placeholders(string text) =>
        PlaceholderRegex().Matches(text).Select(m => m.Groups["index"].Value).ToHashSet(StringComparer.Ordinal);

    [GeneratedRegex(@"\{(?<index>\d+)(?:[,:][^}]*)?\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex("[ąćęłńóśźżĄĆĘŁŃÓŚŹŻ]", RegexOptions.CultureInvariant)]
    private static partial Regex PolishLetter();
}
