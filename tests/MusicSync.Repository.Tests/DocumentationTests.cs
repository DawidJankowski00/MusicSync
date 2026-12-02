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
}
