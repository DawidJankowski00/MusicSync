using System.Text;

namespace MusicSync.PcServer.Tests.Playlists;

/// <summary>
/// Udawany program <c>spotdl</c> (skrypt PowerShell) dla <c>spotdl save</c>: zapisuje argumenty do pliku
/// i zachowuje się według trybu — kopiuje fiksturę do <c>--save-file</c>, kończy się błędem, nic nie zapisuje
/// albo czeka. Działa bez spotDL i bez sieci; wszystko w folderze tymczasowym.
/// </summary>
internal sealed class FakeSpotdl : IDisposable
{
    public enum Mode
    {
        WriteFixture,
        FailUnavailable,
        ExitZeroWithoutFile,
        Hang
    }

    public FakeSpotdl(Mode mode, string fixtureJson = SpotdlSaveFixtures.ThreeTracksOutOfOrder)
    {
        Root = Path.Combine(Path.GetTempPath(), "musicsync-fake-spotdl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        File.WriteAllText(FixturePath, fixtureJson, new UTF8Encoding(false));
        File.WriteAllText(ScriptPath, BuildScript(mode));
    }

    public string Root { get; }

    public string ScriptPath => Path.Combine(Root, "fake-spotdl.ps1");

    public string ArgsLog => Path.Combine(Root, "spotdl-args.txt");

    private string FixturePath => Path.Combine(Root, "fixture.spotdl");

    /// <summary>Argumenty, z którymi serwer uruchomił "spotdl" (bez argumentów PowerShella).</summary>
    public string[] ReadArgs() => File.Exists(ArgsLog) ? File.ReadAllLines(ArgsLog) : [];

    /// <summary>Ustawienia SpotDl:* uruchamiające ten skrypt zamiast spotdl.</summary>
    public Dictionary<string, string?> ServerSettings() => new()
    {
        ["SpotDl:ExecutablePath"] = "powershell.exe",
        ["SpotDl:PrefixArguments:0"] = "-NoProfile",
        ["SpotDl:PrefixArguments:1"] = "-NonInteractive",
        ["SpotDl:PrefixArguments:2"] = "-ExecutionPolicy",
        ["SpotDl:PrefixArguments:3"] = "Bypass",
        ["SpotDl:PrefixArguments:4"] = "-File",
        ["SpotDl:PrefixArguments:5"] = ScriptPath
    };

    public IReadOnlyList<string> PrefixArguments =>
        ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", ScriptPath];

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (IOException)
        {
            // Proces z trybu Hang mógł jeszcze trzymać plik; folder tymczasowy posprząta system.
        }
    }

    private string BuildScript(Mode mode)
    {
        // Tylko ASCII: Windows PowerShell 5.1 czyta skrypt bez BOM w stronie kodowej ANSI.
        var body = mode switch
        {
            Mode.WriteFixture => $$"""
                [Console]::Out.WriteLine('Found 3 songs in Moja playlista nr 1 (Playlist)')
                Copy-Item -LiteralPath '{{FixturePath}}' -Destination $saveFile
                [Console]::Out.WriteLine('Saved 3 songs to ' + $saveFile)
                exit 0
                """,
            Mode.FailUnavailable => """
                [Console]::Out.WriteLine('Processing query: x')
                [Console]::Out.WriteLine('+-----------------------------------------------------------------------------+')
                [Console]::Out.WriteLine('SpotifyException: Playlist not available or not accessible, make sure it is    ')
                [Console]::Out.WriteLine('public.                                                                        ')
                exit 1
                """,
            Mode.ExitZeroWithoutFile => """
                [Console]::Out.WriteLine('Processing query: x')
                exit 0
                """,
            Mode.Hang => """
                Start-Sleep -Seconds 60
                exit 0
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        return $$"""
            $args | Set-Content -LiteralPath '{{ArgsLog}}' -Encoding UTF8
            $idx = [Array]::IndexOf($args, '--save-file')
            $saveFile = $args[$idx + 1]
            {{body}}
            """;
    }
}
