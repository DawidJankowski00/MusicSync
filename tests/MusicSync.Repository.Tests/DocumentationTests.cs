using System.Text.Json;
using System.Text.RegularExpressions;

namespace MusicSync.Repository.Tests;

/// <summary>
/// Sprawdza zgodność dokumentacji (README, ARCHITECTURE, SETUP_XIAOMI) z rzeczywistym kodem
/// endpointów REST oraz konfiguracją <c>appsettings.Local.json</c>.
/// </summary>
public sealed partial class DocumentationTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Fact]
    public void Required_documentation_files_exist_and_cover_scope_topics()
    {
        var readme = ReadDoc("README.md");
        Assert.Contains("appsettings.Local.json", readme, StringComparison.Ordinal);
        Assert.Contains("spotDl", readme, StringComparison.Ordinal);
        Assert.Contains("spotifyDirect", readme, StringComparison.Ordinal);
        Assert.Contains("PcServer-win-x64.zip", readme, StringComparison.Ordinal);

        var architecture = ReadDoc(Path.Combine("docs", "ARCHITECTURE.md"));
        Assert.Contains("IDownloadProvider", architecture, StringComparison.Ordinal);
        Assert.Contains("sequenceDiagram", architecture, StringComparison.Ordinal);

        var setupXiaomi = ReadDoc(Path.Combine("docs", "SETUP_XIAOMI.md"));
        Assert.Contains("Autostart", setupXiaomi, StringComparison.Ordinal);
        Assert.Contains("Bez ograniczeń", setupXiaomi, StringComparison.Ordinal);
        Assert.Contains("Tailscale", setupXiaomi, StringComparison.Ordinal);
        Assert.Contains("Android Auto", setupXiaomi, StringComparison.Ordinal);
        Assert.Contains("allowBackup", setupXiaomi, StringComparison.Ordinal);
        Assert.Contains("usesCleartextTraffic", setupXiaomi, StringComparison.Ordinal);
    }

    [Fact]
    public void Readme_starts_with_the_five_minute_install_and_keeps_console_steps_for_advanced_users()
    {
        var readme = ReadDoc("README.md");
        var install = readme.IndexOf("## Instalacja w 5 minut", StringComparison.Ordinal);
        var advanced = readme.IndexOf("## Dla zaawansowanych", StringComparison.Ordinal);
        var firstSection = readme.IndexOf("\n## ", StringComparison.Ordinal);

        Assert.True(install >= 0, "README musi mieć sekcję „Instalacja w 5 minut”.");
        Assert.Equal(firstSection + 1, install);
        Assert.True(advanced > install, "Instrukcje konsolowe muszą być niżej, w sekcji „Dla zaawansowanych”.");

        var fiveMinutes = readme[install..readme.IndexOf("## Jak to działa", install, StringComparison.Ordinal)];
        Assert.Contains("MusicSync-Server-Setup.exe", fiveMinutes, StringComparison.Ordinal);
        Assert.Contains("MusicSync.apk", fiveMinutes, StringComparison.Ordinal);
        Assert.Contains("Znajdź komputer w sieci", fiveMinutes, StringComparison.Ordinal);
        Assert.Contains("Klucz dostępu", fiveMinutes, StringComparison.Ordinal);
        Assert.DoesNotContain("```powershell", fiveMinutes, StringComparison.Ordinal);

        // Odpowiedź właściciela (Q9): bez certyfikatu, ostrzeżenie SmartScreen opisane krok po kroku.
        Assert.Contains("System Windows ochronił ten komputer", fiveMinutes, StringComparison.Ordinal);
        Assert.Contains("Więcej informacji", fiveMinutes, StringComparison.Ordinal);
        Assert.Contains("Uruchom mimo to", fiveMinutes, StringComparison.Ordinal);
    }

    [Fact]
    public void Setup_guide_describes_find_computer_and_what_to_do_when_nothing_is_found()
    {
        var setup = ReadDoc(Path.Combine("docs", "SETUP_XIAOMI.md"));

        Assert.Contains("### 3.1. Znajdź komputer w sieci", setup, StringComparison.Ordinal);
        Assert.Contains("### 3.2. Telefon nie znajduje komputera", setup, StringComparison.Ordinal);
        Assert.Contains("### 3.3. Adres wpisany ręcznie", setup, StringComparison.Ordinal);
        Assert.Contains("tej samej sieci", setup, StringComparison.Ordinal);
        Assert.Contains("UDP 5223", setup, StringComparison.Ordinal);
        Assert.Contains("Tailscale", setup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("docs/SETUP_XIAOMI.md")]
    public void Every_image_and_local_link_with_an_anchor_points_to_something_that_exists(string document)
    {
        var path = Path.Combine(RepositoryRoot, document.Replace('/', Path.DirectorySeparatorChar));
        var directory = Path.GetDirectoryName(path)!;
        var text = File.ReadAllText(path);

        foreach (Match image in ImageRegex().Matches(text))
        {
            var target = Path.GetFullPath(Path.Combine(directory, image.Groups["path"].Value));
            Assert.True(File.Exists(target), $"{document}: brak obrazu {image.Groups["path"].Value}");
        }

        foreach (Match link in AnchorLinkRegex().Matches(text))
        {
            var file = link.Groups["file"].Value;
            var targetPath = file.Length == 0 ? path : Path.GetFullPath(Path.Combine(directory, file));
            Assert.True(File.Exists(targetPath), $"{document}: brak pliku {file}");

            var anchors = HeadingRegex()
                .Matches(File.ReadAllText(targetPath))
                .Select(h => GitHubAnchor(h.Groups["title"].Value))
                .ToHashSet(StringComparer.Ordinal);
            Assert.True(
                anchors.Contains(link.Groups["anchor"].Value),
                $"{document}: odnośnik {link.Value} nie trafia w żaden nagłówek.");
        }
    }

    /// <summary>Kotwica nagłówka tak jak na GitHubie: małe litery, bez interpunkcji, spacje na myślniki.</summary>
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

    [Fact]
    public void Readme_appsettings_local_example_is_valid_json_with_required_server_settings()
    {
        var readme = ReadDoc("README.md");
        var match = AppsettingsBlockRegex().Match(readme);
        Assert.True(match.Success, "README.md musi zawierać blok <!-- config:appsettings.Local.json --> z kodem JSON.");

        using var doc = JsonDocument.Parse(match.Groups["json"].Value);
        Assert.True(doc.RootElement.TryGetProperty("Server", out var server));
        Assert.True(server.TryGetProperty("ApiKey", out var apiKey));
        Assert.False(string.IsNullOrWhiteSpace(apiKey.GetString()));
        Assert.True(server.TryGetProperty("Port", out var port));
        Assert.True(port.GetInt32() > 0);
    }

    private static string ReadDoc(string relativePath)
    {
        var fullPath = Path.Combine(RepositoryRoot, relativePath);
        Assert.True(File.Exists(fullPath), $"Brak pliku dokumentacji: {relativePath}");
        return File.ReadAllText(fullPath);
    }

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
}
