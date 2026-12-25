using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MusicSync.PcServer.Localization;
using MusicSync.PcServer.Resources;

namespace MusicSync.PcServer.Tests.Localization;

/// <summary>
/// The server's texts for the phone are complete in both languages, and server code (log templates,
/// exception texts) has no Polish left in string literals.
/// </summary>
public sealed partial class ServerMessagesResourceTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();
    private static readonly string ResourcesDirectory = Path.Combine(RepositoryRoot, "src", "MusicSync.PcServer", "Resources");

    [Fact]
    public void Every_english_text_has_a_polish_text_with_the_same_placeholders()
    {
        var english = ReadResx("ServerMessages.resx");
        var polish = ReadResx("ServerMessages.pl.resx");

        Assert.Equal(english.Keys.Order(StringComparer.Ordinal), polish.Keys.Order(StringComparer.Ordinal));
        foreach (var (key, text) in english)
        {
            Assert.False(string.IsNullOrWhiteSpace(text), $"{key}: empty English text.");
            Assert.False(string.IsNullOrWhiteSpace(polish[key]), $"{key}: empty Polish text.");
            Assert.False(PolishLetterRegex().IsMatch(text), $"{key}: Polish letters in the English text: {text}");
            Assert.Equal(Placeholders(text), Placeholders(polish[key]));
        }
    }

    [Fact]
    public void The_compiled_resources_give_polish_and_english_texts()
    {
        var polish = ReadResx("ServerMessages.pl.resx");
        foreach (var (key, text) in ReadResx("ServerMessages.resx"))
        {
            Assert.Equal(text, ServerMessages.ResourceManager.GetString(key, ServerCulture.English));
            Assert.Equal(polish[key], ServerMessages.ResourceManager.GetString(key, ServerCulture.Polish));
        }
    }

    [Fact]
    public void Server_and_shared_code_has_no_polish_in_string_literals()
    {
        var offenders = new List<string>();
        foreach (var project in new[] { "MusicSync.PcServer", "MusicSync.Shared" })
        {
            var projectDirectory = Path.Combine(RepositoryRoot, "src", project);
            foreach (var file in Directory.EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(projectDirectory, file);
                if (relative.StartsWith("bin", StringComparison.Ordinal) || relative.StartsWith("obj", StringComparison.Ordinal))
                {
                    continue;
                }

                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    var code = lines[i].TrimStart();
                    if (code.StartsWith("//", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (StringLiteralRegex().Matches(code).Any(m => PolishLetterRegex().IsMatch(m.Value) || PolishWordRegex().IsMatch(m.Value)))
                    {
                        offenders.Add($"{project}/{relative}:{i + 1}: {code}");
                    }
                }
            }
        }

        Assert.True(offenders.Count == 0, "Polish text in server code (use English, or ServerMessages for the phone):\n" + string.Join('\n', offenders));
    }

    private static Dictionary<string, string> ReadResx(string fileName) =>
        XDocument.Load(Path.Combine(ResourcesDirectory, fileName))
            .Root!
            .Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? string.Empty, StringComparer.Ordinal);

    private static string[] Placeholders(string text) =>
        PlaceholderRegex().Matches(text).Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray();

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "MusicSync.PcServer")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Repository root with src/MusicSync.PcServer not found.");
    }

    [GeneratedRegex(@"\{\d+(?:[:,][^}]*)?\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex("[ąćęłńóśźżĄĆĘŁŃÓŚŹŻ]", RegexOptions.CultureInvariant)]
    private static partial Regex PolishLetterRegex();

    // Polish texts can also be written without any Polish letter ("Zadanie dodane do kolejki.").
    [GeneratedRegex(
        @"\b(zadani[ea]|kolejk[ai]|silnika?|pobierani[ea]|pobrano|uruchamianie|nieznany|wykonawca|oczekiwano|otrzymano|utworu|plik[ui]?|serwera?|telefonu?|oraz|jest|nie)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PolishWordRegex();

    [GeneratedRegex(@"""(?:[^""\\]|\\.)*""", RegexOptions.CultureInvariant)]
    private static partial Regex StringLiteralRegex();
}
