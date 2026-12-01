using System.Diagnostics;

namespace MusicSync.Repository.Tests;

/// <summary>
/// Sprawdza reguły .gitignore z planu na kopii pliku w tymczasowym repozytorium git,
/// bez globalnej konfiguracji wykluczeń właściciela.
/// </summary>
public sealed class GitignoreTests : IDisposable
{
    private readonly string _root;
    private readonly string _repo;
    private readonly string _emptyExcludes;

    public GitignoreTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "musicsync-gitignore-" + Guid.NewGuid().ToString("N"));
        _repo = Path.Combine(_root, "repo");
        Directory.CreateDirectory(_repo);
        _emptyExcludes = Path.Combine(_root, "empty-excludes");
        File.WriteAllText(_emptyExcludes, string.Empty);

        File.Copy(Path.Combine(FindRepositoryRoot(), ".gitignore"), Path.Combine(_repo, ".gitignore"));
        var (exitCode, output) = RunGit("-c", "init.defaultBranch=main", "init", "-q");
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"git init failed ({exitCode}): {output}");
        }
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal); // pliki w .git bywają tylko do odczytu
        }
        Directory.Delete(_root, recursive: true);
    }

    [Theory]
    // Sekrety i konfiguracja lokalna
    [InlineData("src/MusicSync.PcServer/appsettings.Local.json")]
    [InlineData("src/MusicSync.PcServer/secrets.json")]
    // Narzędzia pobierane automatycznie
    [InlineData("tools/yt-dlp.exe")]
    [InlineData("src/MusicSync.PcServer/tools/yt-dlp.exe")]
    [InlineData("src/MusicSync.PcServer/tools/ffmpeg/bin/ffmpeg.exe")]
    // Foldery robocze i multimedia
    [InlineData("src/MusicSync.PcServer/downloads/job-1/notes.txt")]
    [InlineData("music/Artist - Title.mp3")]
    [InlineData("music/Artist - Title.m4a")]
    [InlineData("music/Artist - Title.flac")]
    [InlineData("music/Artist - Title.webm")]
    // Klucze podpisywania Androida
    [InlineData("src/MusicSync.AndroidApp/release.keystore")]
    [InlineData("upload.jks")]
    // Wyniki budowania (szablon dotnet)
    [InlineData("src/MusicSync.Shared/bin/Debug/MusicSync.Shared.dll")]
    [InlineData("src/MusicSync.Shared/obj/project.assets.json")]
    public void Ignores(string path)
    {
        CreateFile(path);
        Assert.True(IsIgnored(path), $"{path} should be ignored by .gitignore");
    }

    [Theory]
    [InlineData("MusicSync.sln")]
    [InlineData("src/MusicSync.PcServer/Program.cs")]
    [InlineData("src/MusicSync.PcServer/appsettings.json")]
    [InlineData("src/MusicSync.PcServer/appsettings.Development.json")]
    [InlineData("src/MusicSync.PcServer/Services/ToolBootstrapper.cs")]
    [InlineData("tests/MusicSync.PcServer.Tests/Tools/ToolBootstrapperTests.cs")]
    [InlineData("src/MusicSync.AndroidApp/Platforms/Android/MediaStoreSaver.cs")]
    [InlineData(".github/workflows/release.yml")]
    [InlineData("docs/ARCHITECTURE.md")]
    public void Keeps(string path)
    {
        CreateFile(path);
        Assert.False(IsIgnored(path), $"{path} must stay tracked");
    }

    [Fact]
    public void Keeps_test_Tools_directory_when_core_ignorecase_is_true()
    {
        const string testFile = "tests/MusicSync.PcServer.Tests/Tools/ToolBootstrapperTests.cs";
        const string binaryToolFile = "src/MusicSync.PcServer/tools/yt-dlp.exe";

        CreateFile(testFile);
        CreateFile(binaryToolFile);

        var (testExitCode, testOutput) = RunGit(
            "-c", "core.ignorecase=true",
            "-c", $"core.excludesFile={_emptyExcludes}",
            "check-ignore", "-q", "--", testFile);
        Assert.True(testExitCode == 1, $"Expected {testFile} not to be ignored (exit={testExitCode}): {testOutput}");

        var (binExitCode, binOutput) = RunGit(
            "-c", "core.ignorecase=true",
            "-c", $"core.excludesFile={_emptyExcludes}",
            "check-ignore", "-q", "--", binaryToolFile);
        Assert.True(binExitCode == 0, $"Expected {binaryToolFile} to be ignored (exit={binExitCode}): {binOutput}");
    }

    private void CreateFile(string relativePath)
    {
        var full = Path.Combine(_repo, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "x");
    }

    private bool IsIgnored(string relativePath)
    {
        // git check-ignore: 0 = ignorowany, 1 = nieignorowany, inny kod = błąd.
        var (exitCode, output) = RunGit("-c", $"core.excludesFile={_emptyExcludes}", "check-ignore", "-q", "--", relativePath);
        return exitCode switch
        {
            0 => true,
            1 => false,
            _ => throw new InvalidOperationException($"git check-ignore failed ({exitCode}): {output}"),
        };
    }

    private (int ExitCode, string Output) RunGit(params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = _repo,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MusicSync.sln")))
            {
                return dir.FullName;
            }
        }
        throw new InvalidOperationException("MusicSync.sln not found above " + AppContext.BaseDirectory);
    }
}
