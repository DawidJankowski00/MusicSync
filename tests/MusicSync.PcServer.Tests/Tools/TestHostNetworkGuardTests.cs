namespace MusicSync.PcServer.Tests.Tools;

/// <summary>
/// Strażnik: każdy test, który hostuje prawdziwy serwer (<c>WebApplicationFactory&lt;Program&gt;</c> albo
/// <c>Program.BuildApp</c>), musi wyłączyć pobieranie narzędzi przy starcie i samodzielny spotDL.
/// Inaczej test łączyłby się z prawdziwym GitHubem i ściągał ~150 MB narzędzi.
/// </summary>
public sealed class TestHostNetworkGuardTests
{
    private static readonly string[] HostMarkers = [": WebApplicationFactory<Program>", "Program.BuildApp("];

    private static readonly string[] RequiredSettings =
    [
        "[\"Tools:DownloadMissingOnStartup\"] = \"false\"",
        "[\"Tools:SpotDlStandaloneDownload\"] = \"false\""
    ];

    [Fact]
    public void Every_test_server_host_disables_tool_downloads_from_github()
    {
        var testsRoot = FindTestProjectDirectory();
        var hostFiles = Directory
            .EnumerateFiles(testsRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(testsRoot, path))
            .Where(path => !path.EndsWith(nameof(TestHostNetworkGuardTests) + ".cs", StringComparison.Ordinal))
            .Select(path => (Path: path, Text: File.ReadAllText(path)))
            .Where(file => HostMarkers.Any(marker => file.Text.Contains(marker, StringComparison.Ordinal)))
            .ToList();

        Assert.NotEmpty(hostFiles);

        var offenders = hostFiles
            .Where(file => RequiredSettings.Any(setting => !file.Text.Contains(setting, StringComparison.Ordinal)))
            .Select(file => Path.GetRelativePath(testsRoot, file.Path))
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "Te hosty testowe nie wyłączają pobierania narzędzi z GitHuba: " + string.Join(", ", offenders));
    }

    private static bool IsBuildOutput(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
               relative.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string FindTestProjectDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MusicSync.PcServer.Tests.csproj")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Nie znaleziono katalogu projektu testów.");
    }
}
