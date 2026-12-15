using System.Text.RegularExpressions;

namespace MusicSync.Repository.Tests;

/// <summary>
/// Pilnuje zasad bezpieczeństwa i poprawności workflow wydania (.github/workflows/release.yml):
/// wyzwalanie tagiem v*, minimalne uprawnienia, sekrety tylko przez env, brak wyrażeń ${{ }} w skryptach,
/// podpis APK z hasłami przez env:, keystore poza repozytorium i zgodność wersji .NET z Directory.Build.props.
/// </summary>
public sealed partial class ReleaseWorkflowTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();
    private static readonly string WorkflowPath = Path.Combine(RepositoryRoot, ".github", "workflows", "release.yml");

    private static string Workflow => File.ReadAllText(WorkflowPath);

    private static string[] Lines => File.ReadAllLines(WorkflowPath);

    [Fact]
    public void Workflow_runs_only_for_version_tags()
    {
        var onBlock = Block("on:");
        Assert.Contains("tags:", onBlock);
        Assert.Contains("- 'v*'", onBlock);
        Assert.DoesNotContain("pull_request", onBlock);
        Assert.DoesNotContain("branches:", onBlock);
    }

    [Fact]
    public void Default_permissions_are_read_only_and_only_release_job_can_write()
    {
        Assert.Contains("permissions:\n  contents: read", Workflow.ReplaceLineEndings("\n"));

        var writeGrants = Lines.Where(line => line.Trim() == "contents: write").ToList();
        Assert.Single(writeGrants);

        var releaseJob = JobBlock("release");
        Assert.Contains("contents: write", releaseJob);
    }

    [Fact]
    public void Secrets_are_passed_only_through_env_entries()
    {
        var secretLines = Lines.Where(l => SecretExpressionRegex().IsMatch(l)).ToList();
        Assert.NotEmpty(secretLines);
        foreach (var line in secretLines)
        {
            Assert.Matches(EnvSecretLineRegex(), line);
        }
    }

    [Fact]
    public void Run_scripts_contain_no_github_expressions()
    {
        // ${{ }} w skrypcie jest wklejane do kodu przed uruchomieniem (ryzyko wstrzyknięcia) - tylko przez env.
        foreach (var (job, script) in RunScripts())
        {
            Assert.False(script.Contains("${{", StringComparison.Ordinal), $"run script in '{job}' contains ${{{{ }}}}:\n{script}");
        }
    }

    [Fact]
    public void Server_is_published_self_contained_for_win_x64_without_local_secrets()
    {
        var server = JobBlock("server");
        Assert.Contains("runs-on: windows-latest", server);
        Assert.Contains("-r win-x64 --self-contained", server);
        Assert.Contains("PcServer-win-x64.zip", server);
        Assert.Contains("appsettings.Local.json", server); // bezpiecznik przed sekretami w paczce
    }

    [Fact]
    public void Apk_is_signed_with_passwords_from_environment_and_keystore_outside_repository()
    {
        var android = JobBlock("android");

        Assert.Contains("-p:AndroidKeyStore=true", android);
        Assert.Contains("-p:AndroidSigningStorePass=env:ANDROID_KEYSTORE_PASSWORD", android);
        Assert.Contains("-p:AndroidSigningKeyPass=env:ANDROID_KEY_PASSWORD", android);
        Assert.DoesNotMatch(PlainPasswordArgumentRegex(), android);

        Assert.Contains("base64 --decode > \"$RUNNER_TEMP/musicsync-release.keystore\"", android);
        Assert.Contains("-p:AndroidSigningKeyStore=\"$RUNNER_TEMP/musicsync-release.keystore\"", android);
        Assert.Matches(AlwaysRemoveKeystoreRegex(), android);
        Assert.Contains("apksigner\" verify", android);
    }

    [Fact]
    public void Android_target_framework_matches_Directory_Build_props()
    {
        var props = File.ReadAllText(Path.Combine(RepositoryRoot, "Directory.Build.props"));
        var framework = TargetFrameworkRegex().Match(props);
        Assert.True(framework.Success, "MusicSyncTargetFramework not found in Directory.Build.props");

        Assert.Contains($"-f {framework.Groups[1].Value}-android", JobBlock("android"));
    }

    [Fact]
    public void Actions_are_pinned_to_a_version()
    {
        var uses = Lines.Where(l => l.TrimStart().StartsWith("- uses:", StringComparison.Ordinal) ||
                                    l.TrimStart().StartsWith("uses:", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(uses);
        foreach (var line in uses)
        {
            Assert.Matches(PinnedActionRegex(), line);
        }
    }

    [Fact]
    public void Installer_is_built_on_windows_with_tag_version_and_secret_leak_guard()
    {
        var server = JobBlock("server");
        Assert.Contains("tests/MusicSync.PcTray.Tests", server);
        Assert.Contains("ISCC.exe", server);
        Assert.Contains("innosetup", server);
        Assert.Contains("build-installer.ps1 -Version $env:VERSION", server);
        Assert.Contains("installer/build/app", server);
        Assert.Contains("secrets.json", server);
        Assert.Contains("installer/build/app/tools", server);
        Assert.Contains("dist/MusicSync-Server-Setup.exe", server);
    }

    [Fact]
    public void Release_publishes_both_packages_and_checksums()
    {
        var release = JobBlock("release");
        Assert.Contains("needs: [version, server, android, container-publish]", release);
        Assert.Contains("sha256sum MusicSync-Server-Setup.exe PcServer-win-x64.zip MusicSync.apk > SHA256SUMS.txt", release);
        Assert.Contains("dist/MusicSync-Server-Setup.exe dist/PcServer-win-x64.zip dist/MusicSync.apk dist/SHA256SUMS.txt", release);
        Assert.Contains("--verify-tag", release);
    }

    [Fact]
    public void Container_image_is_built_from_the_tag_and_smoke_tested()
    {
        var container = JobBlock("container");
        Assert.Contains("needs: version", container);
        Assert.Contains("--build-arg VERSION=\"$VERSION\"", container);
        Assert.Contains("org.opencontainers.image.source", container);
        Assert.Contains("sh deploy/docker/smoke-test.sh musicsync-server:ci", container);
        Assert.Contains("jq -r .serverVersion", container);
        Assert.DoesNotContain("docker push", container);
        Assert.DoesNotContain("packages: write", container);
    }

    [Fact]
    public void Container_image_is_pushed_only_after_every_build_and_pre_releases_keep_latest()
    {
        var publish = JobBlock("container-publish");
        Assert.Contains("needs: [version, server, android, container]", publish);
        Assert.Contains("packages: write", publish);
        Assert.Contains("--password-stdin", publish);
        Assert.Contains("ghcr.io/${GITHUB_REPOSITORY_OWNER,,}/musicsync-server", publish);
        Assert.Matches(LatestOnlyForStableRegex(), publish);

        // Any packages permission is granted to this one job only, never to the whole workflow.
        var packageGrants = Lines.Where(line => line.TrimStart().StartsWith("packages:", StringComparison.Ordinal)).ToList();
        Assert.Single(packageGrants);
        Assert.Equal("contents: read", Block("permissions:").Trim());

        var release = JobBlock("release");
        Assert.Contains("IMAGE: ${{ needs.container-publish.outputs.image }}", release);
        Assert.Contains("docker pull $IMAGE", release);
    }

    /// <summary>Tekst od wiersza <paramref name="header"/> (kolumna 0) do następnego klucza na kolumnie 0.</summary>
    private static string Block(string header)
    {
        var start = Array.FindIndex(Lines, l => l == header);
        Assert.True(start >= 0, $"'{header}' not found in release.yml");
        var block = Lines.Skip(start + 1).TakeWhile(l => l.Length == 0 || char.IsWhiteSpace(l[0]) || l.StartsWith('#'));
        return string.Join('\n', block);
    }

    /// <summary>Treść joba (klucz na 2 spacjach pod <c>jobs:</c>) do następnego joba.</summary>
    private static string JobBlock(string job)
    {
        var start = Array.FindIndex(Lines, l => l == $"  {job}:");
        Assert.True(start >= 0, $"job '{job}' not found in release.yml");
        var block = Lines.Skip(start + 1).TakeWhile(l => l.Length == 0 || l.StartsWith("    ", StringComparison.Ordinal));
        return string.Join('\n', block);
    }

    /// <summary>Wszystkie skrypty <c>run:</c> (jednowierszowe i blokowe <c>run: |</c>).</summary>
    private static IEnumerable<(string Job, string Script)> RunScripts()
    {
        var job = "?";
        for (var i = 0; i < Lines.Length; i++)
        {
            var line = Lines[i];
            if (JobHeaderRegex().Match(line) is { Success: true } header)
            {
                job = header.Groups[1].Value;
            }

            var run = RunKeyRegex().Match(line);
            if (!run.Success)
            {
                continue;
            }

            var indent = run.Groups[1].Value.Length;
            var inline = run.Groups[2].Value.Trim();
            if (inline != "|")
            {
                yield return (job, inline);
                continue;
            }

            var body = new List<string>();
            for (var j = i + 1; j < Lines.Length; j++)
            {
                var next = Lines[j];
                if (next.Trim().Length > 0 && next.Length - next.TrimStart().Length <= indent)
                {
                    break;
                }

                body.Add(next);
            }

            yield return (job, string.Join('\n', body));
        }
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

    [GeneratedRegex(@"\$\{\{[^}]*\bsecrets\.")]
    private static partial Regex SecretExpressionRegex();

    [GeneratedRegex(@"^\s+[A-Z0-9_]+: \$\{\{ secrets\.[A-Z0-9_]+ \}\}\s*$")]
    private static partial Regex EnvSecretLineRegex();

    [GeneratedRegex(@"AndroidSigning(Store|Key)Pass=(?!env:)")]
    private static partial Regex PlainPasswordArgumentRegex();

    [GeneratedRegex(@"if: always\(\)\s*\n\s*shell: bash\s*\n\s*run: rm -f ""\$RUNNER_TEMP/musicsync-release\.keystore""")]
    private static partial Regex AlwaysRemoveKeystoreRegex();

    [GeneratedRegex(@"<MusicSyncTargetFramework>([^<]+)</MusicSyncTargetFramework>")]
    private static partial Regex TargetFrameworkRegex();

    [GeneratedRegex(@"uses: [\w.-]+/[\w.-]+@v\d+(\.\d+){0,2}\s*$")]
    private static partial Regex PinnedActionRegex();

    [GeneratedRegex(@"^  ([\w-]+):\s*$")]
    private static partial Regex JobHeaderRegex();

    [GeneratedRegex(@"if \[\[ ""\$PRERELEASE"" != ""true"" \]\]; then\s+docker tag musicsync-server:ci ""\$image:latest""\s+docker push ""\$image:latest""")]
    private static partial Regex LatestOnlyForStableRegex();

    [GeneratedRegex(@"^(\s*)(?:- )?run: (.*)$")]
    private static partial Regex RunKeyRegex();
}
