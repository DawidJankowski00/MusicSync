using System.Text.Json;
using System.Text.RegularExpressions;

namespace MusicSync.Repository.Tests;

/// <summary>
/// Keeps the documentation (README, ARCHITECTURE, SETUP_XIAOMI, TESTING_DEVICE, installer README,
/// THIRD_PARTY_NOTICES) in line with the REST endpoints and <c>appsettings.Local.json</c>, and keeps every
/// English file and its Polish <c>*.pl.md</c> copy in step.
/// </summary>
public sealed partial class DocumentationTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Fact]
    public void Required_documentation_files_exist_and_cover_scope_topics()
    {
        foreach (var readmePath in new[] { "README.md", "README.pl.md" })
        {
            var readme = ReadDoc(readmePath);
            Assert.Contains("appsettings.Local.json", readme, StringComparison.Ordinal);
            Assert.Contains("spotDl", readme, StringComparison.Ordinal);
            Assert.Contains("spotifyDirect", readme, StringComparison.Ordinal);
            Assert.Contains("PcServer-win-x64.zip", readme, StringComparison.Ordinal);
        }

        foreach (var architecturePath in new[] { "docs/ARCHITECTURE.md", "docs/ARCHITECTURE.pl.md" })
        {
            var architecture = ReadDoc(architecturePath);
            Assert.Contains("IDownloadProvider", architecture, StringComparison.Ordinal);
            Assert.Contains("sequenceDiagram", architecture, StringComparison.Ordinal);
        }

        foreach (var (setupPath, noRestrictions) in new[] { ("docs/SETUP_XIAOMI.md", "No restrictions"), ("docs/SETUP_XIAOMI.pl.md", "Bez ograniczeń") })
        {
            var setupXiaomi = ReadDoc(setupPath);
            Assert.Contains("Autostart", setupXiaomi, StringComparison.Ordinal);
            Assert.Contains(noRestrictions, setupXiaomi, StringComparison.Ordinal);
            Assert.Contains("Tailscale", setupXiaomi, StringComparison.Ordinal);
            Assert.Contains("Android Auto", setupXiaomi, StringComparison.Ordinal);
            Assert.Contains("allowBackup", setupXiaomi, StringComparison.Ordinal);
            Assert.Contains("usesCleartextTraffic", setupXiaomi, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Readme_starts_with_the_five_minute_install_and_keeps_console_steps_for_advanced_users()
    {
        var enReadme = ReadDoc("README.md");
        var enInstall = enReadme.IndexOf("## 5-Minute Install", StringComparison.Ordinal);
        var enAdvanced = enReadme.IndexOf("## For Advanced Users", StringComparison.Ordinal);
        var enFirstSection = enReadme.IndexOf("\n## ", StringComparison.Ordinal);

        Assert.True(enInstall >= 0, "README.md must have the \"5-Minute Install\" section.");
        Assert.Equal(enFirstSection + 1, enInstall);
        Assert.True(enAdvanced > enInstall, "Console instructions must be lower, under \"For Advanced Users\".");

        var enFiveMinutes = enReadme[enInstall..enReadme.IndexOf("## How It Works", enInstall, StringComparison.Ordinal)];
        Assert.Contains("MusicSync-Server-Setup.exe", enFiveMinutes, StringComparison.Ordinal);
        Assert.Contains("MusicSync.apk", enFiveMinutes, StringComparison.Ordinal);
        Assert.Contains("Access key", enFiveMinutes, StringComparison.Ordinal);
        Assert.DoesNotContain("```powershell", enFiveMinutes, StringComparison.Ordinal);
        Assert.Contains("Windows protected your PC", enFiveMinutes, StringComparison.Ordinal);
        Assert.Contains("More info", enFiveMinutes, StringComparison.Ordinal);
        Assert.Contains("Run anyway", enFiveMinutes, StringComparison.Ordinal);

        var plReadme = ReadDoc("README.pl.md");
        var plInstall = plReadme.IndexOf("## Instalacja w 5 minut", StringComparison.Ordinal);
        var plAdvanced = plReadme.IndexOf("## Dla zaawansowanych", StringComparison.Ordinal);
        var plFirstSection = plReadme.IndexOf("\n## ", StringComparison.Ordinal);

        Assert.True(plInstall >= 0, "README.pl.md must have the \"Instalacja w 5 minut\" section.");
        Assert.Equal(plFirstSection + 1, plInstall);
        Assert.True(plAdvanced > plInstall, "README.pl.md: console instructions must be lower, under \"Dla zaawansowanych\".");

        var plFiveMinutes = plReadme[plInstall..plReadme.IndexOf("## Jak to działa", plInstall, StringComparison.Ordinal)];
        Assert.Contains("MusicSync-Server-Setup.exe", plFiveMinutes, StringComparison.Ordinal);
        Assert.Contains("MusicSync.apk", plFiveMinutes, StringComparison.Ordinal);
        Assert.Contains("Znajdź komputer w sieci", plFiveMinutes, StringComparison.Ordinal);
        Assert.Contains("Klucz dostępu", plFiveMinutes, StringComparison.Ordinal);
        Assert.DoesNotContain("```powershell", plFiveMinutes, StringComparison.Ordinal);

        // Owner's answer (Q9): no certificate, so the SmartScreen warning is described step by step.
        Assert.Contains("System Windows ochronił ten komputer", plFiveMinutes, StringComparison.Ordinal);
        Assert.Contains("Więcej informacji", plFiveMinutes, StringComparison.Ordinal);
        Assert.Contains("Uruchom mimo to", plFiveMinutes, StringComparison.Ordinal);
    }

    [Fact]
    public void Readme_english_and_polish_share_section_structure_and_language_links()
    {
        var enReadme = ReadDoc("README.md");
        var plReadme = ReadDoc("README.pl.md");

        var enHeader = enReadme[..enReadme.IndexOf("\n## ", StringComparison.Ordinal)];
        var plHeader = plReadme[..plReadme.IndexOf("\n## ", StringComparison.Ordinal)];

        Assert.Contains("[Polski](README.pl.md)", enHeader, StringComparison.Ordinal);
        Assert.Contains("[English](README.md)", plHeader, StringComparison.Ordinal);

        var enLevels = ExtractSectionLevels(enReadme);
        var plLevels = ExtractSectionLevels(plReadme);

        Assert.NotEmpty(enLevels);
        Assert.Equal(enLevels, plLevels);
    }

    private static IReadOnlyList<int> ExtractSectionLevels(string markdown)
    {
        var withoutCode = FencedCodeBlockRegex().Replace(markdown, string.Empty);
        return SectionHeadingRegex()
            .Matches(withoutCode)
            .Select(m => m.Groups["hashes"].Value.Length)
            .ToArray();
    }

    [Theory]
    [InlineData("docs/SETUP_XIAOMI.md", "### 3.1. Find Computer on the Network", "### 3.2. The Phone Cannot Find the Computer", "### 3.3. Entering the Address Manually", "same Wi-Fi network")]
    [InlineData("docs/SETUP_XIAOMI.pl.md", "### 3.1. Znajdź komputer w sieci", "### 3.2. Telefon nie znajduje komputera", "### 3.3. Adres wpisany ręcznie", "tej samej sieci")]
    public void Setup_guide_describes_find_computer_and_what_to_do_when_nothing_is_found(
        string document, string findHeading, string notFoundHeading, string manualHeading, string sameNetwork)
    {
        var setup = ReadDoc(document);

        Assert.Contains(findHeading, setup, StringComparison.Ordinal);
        Assert.Contains(notFoundHeading, setup, StringComparison.Ordinal);
        Assert.Contains(manualHeading, setup, StringComparison.Ordinal);
        Assert.Contains(sameNetwork, setup, StringComparison.Ordinal);
        Assert.Contains("UDP 5223", setup, StringComparison.Ordinal);
        Assert.Contains("Tailscale", setup, StringComparison.Ordinal);
    }

    /// <summary>Every English documentation file that has a Polish copy, as repository-relative paths.</summary>
    public static TheoryData<string> TranslatedDocuments()
    {
        var data = new TheoryData<string>();
        foreach (var english in EnglishDocumentsWithPolishCopy())
        {
            data.Add(english);
        }

        return data;
    }

    /// <summary>Every English file with a Polish copy and every Polish copy.</summary>
    public static TheoryData<string> AllTranslatedDocuments()
    {
        var data = new TheoryData<string>();
        foreach (var english in EnglishDocumentsWithPolishCopy())
        {
            data.Add(english);
            data.Add(PolishCopyOf(english));
        }

        return data;
    }

    [Fact]
    public void Every_document_that_must_be_translated_has_a_polish_copy()
    {
        var translated = EnglishDocumentsWithPolishCopy().ToHashSet(StringComparer.Ordinal);
        string[] required =
        [
            "README.md",
            "THIRD_PARTY_NOTICES.md",
            "docs/ARCHITECTURE.md",
            "docs/HOME_SERVER.md",
            "docs/SETUP_XIAOMI.md",
            "docs/TESTING_DEVICE.md",
            "installer/README.md",
        ];

        foreach (var document in required)
        {
            Assert.True(translated.Contains(document), $"{document} has no Polish copy {PolishCopyOf(document)}.");
        }

        var orphans = Directory
            .EnumerateFiles(RepositoryRoot, "*.pl.md", SearchOption.AllDirectories)
            .Select(RelativePath)
            .Where(path => !IsIgnoredPath(path))
            .Where(path => !File.Exists(Path.Combine(RepositoryRoot, EnglishOriginalOf(path))))
            .ToArray();
        Assert.True(orphans.Length == 0, $"Polish copies without an English file: {string.Join(", ", orphans)}");
    }

    [Theory]
    [MemberData(nameof(TranslatedDocuments))]
    public void English_and_polish_copies_have_the_same_headings_and_language_links(string english)
    {
        var polish = PolishCopyOf(english);
        var englishText = ReadDoc(english);
        var polishText = ReadDoc(polish);

        var englishLevels = HeadingLevels(englishText);
        var polishLevels = HeadingLevels(polishText);
        Assert.NotEmpty(englishLevels);
        Assert.True(
            englishLevels.SequenceEqual(polishLevels),
            $"{english} has headings [{string.Join(", ", englishLevels)}], {polish} has [{string.Join(", ", polishLevels)}].");

        var englishName = Path.GetFileName(english);
        var polishName = Path.GetFileName(polish);
        Assert.Contains($"**English** | [Polski]({polishName})", TopOf(englishText), StringComparison.Ordinal);
        Assert.Contains($"[English]({englishName}) | **Polski**", TopOf(polishText), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(AllTranslatedDocuments))]
    public void Documents_link_to_documents_in_their_own_language(string document)
    {
        var path = Path.Combine(RepositoryRoot, document);
        var directory = Path.GetDirectoryName(path)!;
        var isPolish = document.EndsWith(".pl.md", StringComparison.Ordinal);
        var text = ReadDoc(document);
        var languageLine = TopOf(text);

        foreach (Match link in LocalMarkdownLinkRegex().Matches(text))
        {
            if (languageLine.Contains(link.Value, StringComparison.Ordinal))
            {
                continue;
            }

            var target = RelativePath(Path.GetFullPath(Path.Combine(directory, link.Groups["file"].Value)));
            if (isPolish && !target.EndsWith(".pl.md", StringComparison.Ordinal))
            {
                Assert.False(
                    File.Exists(Path.Combine(RepositoryRoot, PolishCopyOf(target))),
                    $"{document}: {link.Value} should point to the Polish copy {PolishCopyOf(target)}.");
            }

            if (!isPolish)
            {
                Assert.False(
                    target.EndsWith(".pl.md", StringComparison.Ordinal),
                    $"{document}: {link.Value} points to a Polish copy; link the English file.");
            }
        }
    }

    [Theory]
    [MemberData(nameof(AllTranslatedDocuments))]
    public void Every_image_and_local_link_with_an_anchor_points_to_something_that_exists(string document)
    {
        var path = Path.Combine(RepositoryRoot, document.Replace('/', Path.DirectorySeparatorChar));
        var directory = Path.GetDirectoryName(path)!;
        var text = File.ReadAllText(path);

        foreach (Match image in ImageRegex().Matches(text))
        {
            var target = Path.GetFullPath(Path.Combine(directory, image.Groups["path"].Value));
            Assert.True(File.Exists(target), $"{document}: missing image {image.Groups["path"].Value}");
        }

        foreach (Match link in AnchorLinkRegex().Matches(text))
        {
            var file = link.Groups["file"].Value;
            var targetPath = file.Length == 0 ? path : Path.GetFullPath(Path.Combine(directory, file));
            Assert.True(File.Exists(targetPath), $"{document}: missing file {file}");

            var anchors = HeadingRegex()
                .Matches(File.ReadAllText(targetPath))
                .Select(h => GitHubAnchor(h.Groups["title"].Value))
                .ToHashSet(StringComparer.Ordinal);
            Assert.True(
                anchors.Contains(link.Groups["anchor"].Value),
                $"{document}: link {link.Value} does not match any heading.");
        }
    }

    [Theory]
    [MemberData(nameof(AllTranslatedDocuments))]
    public void Every_screenshot_is_in_the_language_of_the_document(string document)
    {
        var text = ReadDoc(document);
        var isPolish = document.EndsWith(".pl.md", StringComparison.Ordinal);
        var expected = isPolish ? "-pl.png" : "-en.png";

        foreach (Match image in ImageRegex().Matches(text))
        {
            var target = image.Groups["path"].Value;
            if (!target.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Assert.True(
                target.EndsWith(expected, StringComparison.Ordinal),
                $"{document}: screenshot {target} should be the {(isPolish ? "Polish" : "English")} one (*{expected}).");
        }
    }

    /// <summary>A heading anchor as GitHub builds it: lower case, no punctuation, spaces become hyphens.</summary>
    private static string GitHubAnchor(string title)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var c in title.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_')
            {
                builder.Append(c);
            }
            else if (c == ' ')
            {
                builder.Append('-');
            }
        }

        return builder.ToString();
    }

    [Fact]
    public void Every_endpoint_documented_in_ARCHITECTURE_matches_code_routes()
    {
        var architecture = ReadDoc(Path.Combine("docs", "ARCHITECTURE.md"));
        var documented = DocumentedEndpointRegex()
            .Matches(architecture)
            .Select(m => $"{m.Groups["method"].Value.ToUpperInvariant()} {NormalizeRoute(m.Groups["route"].Value)}")
            .ToHashSet(StringComparer.Ordinal);

        var endpointsDir = Path.Combine(RepositoryRoot, "src", "MusicSync.PcServer", "Endpoints");
        var mapped = Directory
            .EnumerateFiles(endpointsDir, "*.cs", SearchOption.AllDirectories)
            .SelectMany(file => MappedEndpointRegex().Matches(File.ReadAllText(file)))
            .Select(m => $"{m.Groups["method"].Value.ToUpperInvariant()} {NormalizeRoute(m.Groups["route"].Value)}")
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(documented);
        Assert.NotEmpty(mapped);
        Assert.Equal(mapped.OrderBy(x => x, StringComparer.Ordinal), documented.OrderBy(x => x, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("README.pl.md")]
    public void Readme_appsettings_local_example_is_valid_json_with_required_server_settings(string readmeFile)
    {
        var readme = ReadDoc(readmeFile);
        var match = AppsettingsBlockRegex().Match(readme);
        Assert.True(match.Success, $"{readmeFile} must contain a <!-- config:appsettings.Local.json --> block with JSON.");

        using var doc = JsonDocument.Parse(match.Groups["json"].Value);
        Assert.True(doc.RootElement.TryGetProperty("Server", out var server));
        Assert.True(server.TryGetProperty("ApiKey", out var apiKey));
        Assert.False(string.IsNullOrWhiteSpace(apiKey.GetString()));
        Assert.True(server.TryGetProperty("Port", out var port));
        Assert.True(port.GetInt32() > 0);
    }

    [Fact]
    public void Readme_contains_the_legal_notice_in_english_and_polish()
    {
        var enReadme = ReadDoc("README.md");
        Assert.DoesNotContain("A private app", enReadme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("self-hosted personal tool", enReadme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("## Music Sourcing and Legal Notice", enReadme, StringComparison.Ordinal);
        Assert.Contains("YouTube", enReadme, StringComparison.Ordinal);
        Assert.Contains("Terms of Service", enReadme, StringComparison.Ordinal);
        Assert.Contains("not affiliated with", enReadme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("does not support unauthorized downloading of copyrighted material", enReadme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("## License", enReadme, StringComparison.Ordinal);
        Assert.Contains("[MIT License](LICENSE)", enReadme, StringComparison.Ordinal);

        var plReadme = ReadDoc("README.pl.md");
        Assert.DoesNotContain("Prywatna aplikacja", plReadme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("self-hosted", plReadme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("## Źródła muzyki i nota prawna", plReadme, StringComparison.Ordinal);
        Assert.Contains("YouTube", plReadme, StringComparison.Ordinal);
        Assert.Contains("regulamin Spotify", plReadme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("nie jest powiązany ze Spotify ani YouTube", plReadme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("nie wspiera nieuprawnionego pobierania materiałów chronionych prawem autorskim", plReadme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("## Licencja", plReadme, StringComparison.Ordinal);
        Assert.Contains("[MIT](LICENSE)", plReadme, StringComparison.Ordinal);
    }

    [Fact]
    public void Public_documentation_contains_no_internal_task_ids()
    {
        string[] publicDocs =
        [
            "README.md",
            "README.pl.md",
            "THIRD_PARTY_NOTICES.md",
            "THIRD_PARTY_NOTICES.pl.md",
            "docs/ARCHITECTURE.md",
            "docs/ARCHITECTURE.pl.md",
            "docs/HOME_SERVER.md",
            "docs/HOME_SERVER.pl.md",
            "docs/SETUP_XIAOMI.md",
            "docs/SETUP_XIAOMI.pl.md",
            "docs/TESTING_DEVICE.md",
            "docs/TESTING_DEVICE.pl.md",
            "installer/README.md",
            "installer/README.pl.md",
            "SECURITY.md",
            "CONTRIBUTING.md",
        ];

        var offenders = new List<string>();
        foreach (var relativePath in publicDocs)
        {
            var text = ReadDoc(relativePath);
            var lines = text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (Match match in InternalTaskIdRegex().Matches(lines[i]))
                {
                    offenders.Add($"{relativePath}:{i + 1}: {match.Value}");
                }
            }
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void Security_and_contributing_guides_exist_and_are_linked_from_readme()
    {
        var security = ReadDoc("SECURITY.md");
        Assert.Contains("Private Vulnerability Reporting", security, StringComparison.Ordinal);
        Assert.Contains("X-Api-Key", security, StringComparison.Ordinal);

        var contributing = ReadDoc("CONTRIBUTING.md");
        Assert.Contains("dotnet test", contributing, StringComparison.Ordinal);

        foreach (var readmePath in new[] { "README.md", "README.pl.md" })
        {
            var readme = ReadDoc(readmePath);
            Assert.Contains("](SECURITY.md)", readme, StringComparison.Ordinal);
            Assert.Contains("](CONTRIBUTING.md)", readme, StringComparison.Ordinal);
        }
    }

    private static string ReadDoc(string relativePath)
    {
        var fullPath = Path.Combine(RepositoryRoot, relativePath);
        Assert.True(File.Exists(fullPath), $"Missing documentation file: {relativePath}");
        return File.ReadAllText(fullPath);
    }

    private static IEnumerable<string> EnglishDocumentsWithPolishCopy() =>
        Directory
            .EnumerateFiles(RepositoryRoot, "*.pl.md", SearchOption.AllDirectories)
            .Select(RelativePath)
            .Where(path => !IsIgnoredPath(path))
            .Select(EnglishOriginalOf)
            .Where(path => File.Exists(Path.Combine(RepositoryRoot, path)))
            .OrderBy(path => path, StringComparer.Ordinal);

    private static string PolishCopyOf(string english) => english[..^".md".Length] + ".pl.md";

    private static string EnglishOriginalOf(string polish) => polish[..^".pl.md".Length] + ".md";

    private static string RelativePath(string fullPath) =>
        Path.GetRelativePath(RepositoryRoot, fullPath).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>Build output, dependencies and agent folders are not documentation.</summary>
    private static bool IsIgnoredPath(string relativePath) =>
        relativePath.Split('/').Any(part =>
            part.StartsWith('.') || part is "bin" or "obj" or "node_modules" or "build" or "dist");

    /// <summary>The text above the first <c>##</c> section (title and language line).</summary>
    private static string TopOf(string markdown)
    {
        var firstSection = markdown.IndexOf("\n## ", StringComparison.Ordinal);
        return firstSection < 0 ? markdown : markdown[..firstSection];
    }

    private static int[] HeadingLevels(string markdown) =>
        AnyHeadingRegex()
            .Matches(FencedCodeBlockRegex().Replace(markdown, string.Empty))
            .Select(m => m.Groups["hashes"].Value.Length)
            .ToArray();

    private static string NormalizeRoute(string route)
    {
        var withoutConstraints = Regex.Replace(route.Trim(), @"\{(?<asterisk>\*?)(?<name>[^:}]+)(?::[^}]+)?\}", "{${name}}");
        return withoutConstraints.TrimEnd('/');
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "MusicSync.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not find repository root containing MusicSync.sln.");
    }

    [GeneratedRegex(@"^###\s+`(?<method>GET|POST|PUT|DELETE)\s+(?<route>/api/[^`\s]+)`", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex DocumentedEndpointRegex();

    [GeneratedRegex(@"\.Map(?<method>Get|Post|Put|Delete)\(\s*""(?<route>/api/[^""]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex MappedEndpointRegex();

    [GeneratedRegex(@"<!--\s*config:appsettings\.Local\.json\s*-->\s*```json\s*(?<json>\{.*?\})\s*```", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex AppsettingsBlockRegex();

    [GeneratedRegex(@"!\[[^\]]*\]\((?<path>[^)\s#]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex ImageRegex();

    [GeneratedRegex(@"\]\((?<file>(?!https?:)[^)\s#]*)#(?<anchor>[^)\s]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex AnchorLinkRegex();

    [GeneratedRegex(@"^#{1,6}\s+(?<title>.+?)\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"```.*?```", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex FencedCodeBlockRegex();

    [GeneratedRegex(@"^(?<hashes>#{2,3})\s+.+?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SectionHeadingRegex();

    [GeneratedRegex(@"^(?<hashes>#{1,6})\s+.+?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex AnyHeadingRegex();

    [GeneratedRegex(@"\]\((?<file>(?![a-z]+:)[^)\s#]+\.md)(?:#[^)\s]*)?\)", RegexOptions.CultureInvariant)]
    private static partial Regex LocalMarkdownLinkRegex();

    [GeneratedRegex(@"\bMS-\d+\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InternalTaskIdRegex();
}
