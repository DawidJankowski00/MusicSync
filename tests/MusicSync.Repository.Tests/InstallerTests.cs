using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MusicSync.Repository.Tests;

/// <summary>
/// Guards MusicSync Server Windows installer invariants: self-contained PcTray publish,
/// firewall rules for the server port and UDP 5223, per-user autostart, settings preservation on upgrade,
/// uninstall cleanup prompt, and English/Polish localization.
/// </summary>
public sealed partial class InstallerTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();
    private static readonly string InstallerDirectory = Path.Combine(RepositoryRoot, "installer");
    private static readonly string IssPath = Path.Combine(InstallerDirectory, "MusicSyncServer.iss");
    private static readonly string FirstRunPath = Path.Combine(InstallerDirectory, "MusicSyncServer.FirstRun.ps1");
    private static readonly string BuildScriptPath = Path.Combine(InstallerDirectory, "build-installer.ps1");

    private static string Iss => File.ReadAllText(IssPath);

    private static string FirstRun => File.ReadAllText(FirstRunPath);

    private static string BuildScript => File.ReadAllText(BuildScriptPath);

    [Fact]
    public void Installer_files_exist_and_install_the_tray_app_with_a_stable_identity()
    {
        Assert.True(File.Exists(IssPath), $"Brak {IssPath}");
        Assert.True(File.Exists(FirstRunPath), $"Brak {FirstRunPath}");
        Assert.True(File.Exists(BuildScriptPath), $"Brak {BuildScriptPath}");
        Assert.True(File.Exists(Path.Combine(InstallerDirectory, "README.md")));

        Assert.Contains("#define MyAppId \"{{39B97B37-5260-40E5-9E10-32FE1E5CC3E3}\"", Iss, StringComparison.Ordinal);
        Assert.Contains("#define MyAppExeName \"MusicSyncServer.exe\"", Iss, StringComparison.Ordinal);
        Assert.Contains("AppId={#MyAppId}", Iss, StringComparison.Ordinal);
        Assert.Contains("DefaultDirName={autopf}\\MusicSync Server", Iss, StringComparison.Ordinal);
        Assert.Contains("OutputBaseFilename=MusicSync-Server-Setup", Iss, StringComparison.Ordinal);
        Assert.Contains("PrivilegesRequired=admin", Iss, StringComparison.Ordinal);
        Assert.Contains("ArchitecturesAllowed=x64compatible", Iss, StringComparison.Ordinal);
        Assert.Contains("ArchitecturesInstallIn64BitMode=x64compatible", Iss, StringComparison.Ordinal);
        Assert.Contains("Source: \"{#SourceDir}\\*\"", Iss, StringComparison.Ordinal);
        Assert.Contains("Name: \"{autoprograms}\\MusicSync Server\"", Iss, StringComparison.Ordinal);
        Assert.Contains("Name: \"{autodesktop}\\MusicSync Server\"", Iss, StringComparison.Ordinal);
        Assert.Contains("Tasks: desktopicon", Iss, StringComparison.Ordinal);
    }

    [Fact]
    public void Firewall_rules_cover_the_server_port_and_udp_5223_for_the_program_on_private_and_public_profiles()
    {
        Assert.Contains("protocol=TCP localport={code:GetServerPort} ", Iss, StringComparison.Ordinal);
        Assert.Contains("DefaultServerPort = 5222;", Iss, StringComparison.Ordinal);
        Assert.Contains("protocol=UDP localport=5223", Iss, StringComparison.Ordinal);
        Assert.Contains("remoteip=LocalSubnet", Iss, StringComparison.Ordinal);
        Assert.Contains("profile=private,public", Iss, StringComparison.Ordinal);
        Assert.Contains("program=\"\"{app}\\{#MyAppExeName}\"\"", Iss, StringComparison.Ordinal);
        Assert.Contains("dir=in action=allow", Iss, StringComparison.Ordinal);
        Assert.Contains("add rule name=\"\"MusicSync Server (TCP)\"\"", Iss, StringComparison.Ordinal);
        Assert.Contains("add rule name=\"\"MusicSync Server (UDP 5223)\"\"", Iss, StringComparison.Ordinal);
    }

    [Fact]
    public void The_installer_and_the_tray_app_use_the_same_rule_names_and_replace_the_old_one()
    {
        var rule = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "MusicSync.PcTray", "Hosting", "FirewallRule.cs"));
        var (name, oldName) = (ConstantValue(rule, "Name"), ConstantValue(rule, "OldName"));

        Assert.Contains($"add rule name=\"\"{name}\"\"", Iss, StringComparison.Ordinal);
        Assert.DoesNotContain($"add rule name=\"\"{oldName}\"\"", Iss, StringComparison.Ordinal);
        Assert.Contains($"DeleteFirewallRule('{name}');", Iss, StringComparison.Ordinal);
        Assert.Contains($"DeleteFirewallRule('{oldName}');", Iss, StringComparison.Ordinal);
        // Before an install or upgrade, and when uninstalling (the third is the procedure itself).
        Assert.Equal(3, Regex.Matches(Iss, @"DeleteFirewallRules\(\);").Count);
    }

    [Theory]
    [InlineData("""{ "Server": { "Port": 5333 } }""", 105333)]
    [InlineData("""{ "server": { "port": "6000" } }""", 106000)]
    [InlineData("""{ "Server": { "ApiKey": "K" } }""", 0)]
    [InlineData("""{ "Server": { "Port": 70000 } }""", 0)]
    [InlineData("{ damaged", 0)]
    [InlineData(null, 0)]
    public void Setup_reads_the_server_port_from_the_settings_of_the_user(string? settings, int expected)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var tempDirectory = Path.Combine(Path.GetTempPath(), "musicsync-installer-port-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            var settingsPath = Path.Combine(tempDirectory, "appsettings.Local.json");
            if (settings is not null)
            {
                File.WriteAllText(settingsPath, settings);
            }

            var exitCode = RunScript("-ExecutablePath", "unused.exe", "-SettingsPath", settingsPath, "-GetPort");

            Assert.Equal(expected, exitCode);
            // Reading changes nothing.
            Assert.Equal(settings, File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : null);
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public void Setup_takes_only_a_port_from_the_script_and_falls_back_to_5222()
    {
        var function = Iss[Iss.IndexOf("function GetServerPort(", StringComparison.Ordinal)..];
        function = function[..function.IndexOf("\nend;", StringComparison.Ordinal)];

        Assert.Contains("ServerPort := DefaultServerPort;", function, StringComparison.Ordinal);
        Assert.Contains("ExecAsOriginalUser(", function, StringComparison.Ordinal);
        Assert.Contains("-GetPort'", function, StringComparison.Ordinal);
        Assert.Contains("(ResultCode > 100000) and (ResultCode <= 165535)", function, StringComparison.Ordinal);
        Assert.Contains("ServerPort := ResultCode - 100000;", function, StringComparison.Ordinal);
    }

    [Fact]
    public void Uninstall_removes_firewall_rules_and_autostart()
    {
        var uninstallStep = Iss[Iss.IndexOf("procedure CurUninstallStepChanged", StringComparison.Ordinal)..];

        Assert.Contains("DeleteFirewallRules();", uninstallStep, StringComparison.Ordinal);
        Assert.Contains("DeleteFirewallRule('MusicSync Server (UDP 5223)')", Iss, StringComparison.Ordinal);
        Assert.Contains("DeleteAutostart()", uninstallStep, StringComparison.Ordinal);
        Assert.Contains("advfirewall firewall delete rule name=\"", Iss, StringComparison.Ordinal);
        Assert.Contains("HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run", Iss, StringComparison.Ordinal);
        Assert.Contains("RunValueName + '\" /f'", Iss, StringComparison.Ordinal);
    }

    [Fact]
    public void Autostart_is_set_for_the_installing_user_and_configuration_opens_after_install()
    {
        Assert.Contains("RunValueName = 'MusicSyncServer'", Iss, StringComparison.Ordinal);
        Assert.Contains("AutostartArgument = '--autostart'", Iss, StringComparison.Ordinal);
        Assert.Contains("-RunValueName", Iss, StringComparison.Ordinal);
        Assert.Contains("-AutostartArgument", Iss, StringComparison.Ordinal);
        Assert.Contains("ExecAsOriginalUser", Iss, StringComparison.Ordinal);
        Assert.Contains("-Launch", Iss, StringComparison.Ordinal);
        Assert.Contains("Name: \"autostart\"", Iss, StringComparison.Ordinal);

        Assert.Contains("HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Run", FirstRun, StringComparison.Ordinal);
        Assert.Contains("New-ItemProperty", FirstRun, StringComparison.Ordinal);
        Assert.Contains("-f $ExecutablePath, $AutostartArgument", FirstRun, StringComparison.Ordinal);
        Assert.Contains("Start-Process -FilePath $ExecutablePath", FirstRun, StringComparison.Ordinal);
        Assert.Contains("Send-MusicSyncActivate -Name ($SingleInstanceName + '.Activate')", FirstRun, StringComparison.Ordinal);
    }

    [Fact]
    public void Installer_uses_the_same_run_value_argument_and_instance_name_as_the_tray_app()
    {
        // If the tray app constants change without updating the installer, autostart or Configuration activation breaks.
        var autostart = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "MusicSync.PcTray", "Hosting", "AutostartManager.cs"));
        var guard = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "MusicSync.PcTray", "Hosting", "SingleInstanceGuard.cs"));

        var valueName = ConstantValue(autostart, "ValueName");
        var argument = ConstantValue(autostart, "AutostartArgument");
        var instanceName = ConstantValue(guard, "DefaultName");

        Assert.Contains($"RunValueName = '{valueName}'", Iss, StringComparison.Ordinal);
        Assert.Contains($"AutostartArgument = '{argument}'", Iss, StringComparison.Ordinal);
        Assert.Contains($"[string]$SingleInstanceName = '{instanceName}'", FirstRun, StringComparison.Ordinal);
        Assert.Contains("#define MyAppExeName \"MusicSyncServer.exe\"", Iss, StringComparison.Ordinal);
        Assert.Contains(
            "<AssemblyName>MusicSyncServer</AssemblyName>",
            File.ReadAllText(Path.Combine(RepositoryRoot, "src", "MusicSync.PcTray", "MusicSync.PcTray.csproj")),
            StringComparison.Ordinal);
    }

    [Fact]
    public void First_run_script_signals_the_running_tray_app_to_open_configuration()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Random event name so the owner's real tray instance (Local\MusicSync.PcTray) is never signaled.
        var name = @"Local\MusicSync.InstallerTests." + Guid.NewGuid().ToString("N");
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate");

        var exitCode = RunScript(
            "-ExecutablePath", "unused.exe",
            "-SignalOnly",
            "-SingleInstanceName", name,
            "-LaunchTimeoutSeconds", "5");

        Assert.Equal(0, exitCode);
        Assert.True(activate.WaitOne(TimeSpan.FromSeconds(1)), "Skrypt nie ustawił zdarzenia aktywacji programu.");
    }

    [Fact]
    public void First_run_script_gives_up_when_the_tray_app_never_starts()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var exitCode = RunScript(
            "-ExecutablePath", "unused.exe",
            "-SignalOnly",
            "-SingleInstanceName", @"Local\MusicSync.InstallerTests." + Guid.NewGuid().ToString("N"),
            "-LaunchTimeoutSeconds", "1");

        Assert.Equal(2, exitCode);
    }

    private static string ConstantValue(string source, string name)
    {
        var match = Regex.Match(source, $@"const string {name} = @?""(?<value>[^""]+)"";");
        Assert.True(match.Success, $"Nie znaleziono stałej {name}.");
        return match.Groups["value"].Value;
    }

    [Fact]
    public void Upgrade_closes_the_running_app_and_does_not_delete_user_settings()
    {
        Assert.Contains("UsePreviousAppDir=yes", Iss, StringComparison.Ordinal);
        Assert.Contains("CloseApplications=force", Iss, StringComparison.Ordinal);
        Assert.Contains("CloseApplicationsFilter={#MyAppExeName}", Iss, StringComparison.Ordinal);
        Assert.Contains("RestartApplications=no", Iss, StringComparison.Ordinal);
        Assert.Contains("apiKeyProperty", FirstRun, StringComparison.Ordinal);
        Assert.Contains("New-MusicSyncApiKey", FirstRun, StringComparison.Ordinal);
    }

    [Fact]
    public void Uninstall_asks_before_removing_configuration_and_downloaded_files()
    {
        Assert.Contains("UninstallSilent", Iss, StringComparison.Ordinal);
        Assert.Contains("MB_YESNO or MB_DEFBUTTON2", Iss, StringComparison.Ordinal);
        Assert.Contains("{userappdata}\\MusicSync", Iss, StringComparison.Ordinal);
        Assert.Contains("{localappdata}\\MusicSync", Iss, StringComparison.Ordinal);
        Assert.Contains("DelTree(DataDir, True, True, True)", Iss, StringComparison.Ordinal);
        Assert.Contains("DELETEUSERDATA", Iss, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_script_publishes_self_contained_tray_app_and_invokes_inno_setup()
    {
        Assert.Contains("src\\MusicSync.PcTray\\MusicSync.PcTray.csproj", BuildScript, StringComparison.Ordinal);
        Assert.Contains("--self-contained true", BuildScript, StringComparison.Ordinal);
        Assert.Contains("-r $Runtime", BuildScript, StringComparison.Ordinal);
        Assert.Contains("ISCC.exe", BuildScript, StringComparison.Ordinal);
        Assert.Contains("MusicSync-Server-Setup.exe", BuildScript, StringComparison.Ordinal);
        Assert.Contains("appsettings.Local.json", BuildScript, StringComparison.Ordinal);
        Assert.Contains("Get-FileHash", BuildScript, StringComparison.Ordinal);
    }

    [Fact]
    public void First_run_script_generates_a_key_and_preserves_an_existing_one_on_upgrade()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var tempDirectory = Path.Combine(Path.GetTempPath(), "musicsync-installer-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            var settingsPath = Path.Combine(tempDirectory, "appsettings.Local.json");
            var fakeExecutable = Path.Combine(tempDirectory, "MusicSyncServer.exe");
            File.WriteAllText(fakeExecutable, string.Empty);

            RunFirstRunScript(settingsPath, fakeExecutable);

            var first = JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
            var firstKey = first["Server"]!["ApiKey"]!.GetValue<string>();
            Assert.Matches(ApiKeyRegex(), firstKey);

            var toolsDirectory = first["Tools"]!["ToolsDirectory"]!.GetValue<string>();
            Assert.EndsWith(Path.Combine("MusicSync", "tools"), toolsDirectory, StringComparison.OrdinalIgnoreCase);

            // Upgrade: existing API key and custom JSON sections stay intact, missing ToolsDirectory is added.
            first.Remove("Tools");
            first["Custom"] = new JsonObject { ["Keep"] = "yes" };
            File.WriteAllText(settingsPath, first.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

            RunFirstRunScript(settingsPath, fakeExecutable);

            var second = JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
            Assert.Equal(firstKey, second["Server"]!["ApiKey"]!.GetValue<string>());
            Assert.Equal("yes", second["Custom"]!["Keep"]!.GetValue<string>());
            Assert.EndsWith(
                Path.Combine("MusicSync", "tools"),
                second["Tools"]!["ToolsDirectory"]!.GetValue<string>(),
                StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    private static void RunFirstRunScript(string settingsPath, string executablePath)
    {
        var exitCode = RunScript(
            "-ExecutablePath", executablePath,
            "-SettingsPath", settingsPath,
            "-SkipAutostart",
            "-SkipLaunch");
        Assert.Equal(0, exitCode);
    }

    [Fact]
    public void Installer_script_has_utf8_bom_so_polish_diacritics_render_correctly()
    {
        var bytes = File.ReadAllBytes(IssPath);
        Assert.True(
            bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            "MusicSyncServer.iss must start with a UTF-8 BOM (EF BB BF) so Inno Setup decodes Polish letters cleanly on any locale.");
    }

    [Fact]
    public void Installer_configures_english_default_and_polish_with_ui_language_detection()
    {
        Assert.Contains("LanguageDetectionMethod=uilanguage", Iss, StringComparison.Ordinal);

        var englishIndex = Iss.IndexOf("Name: \"english\"; MessagesFile: \"compiler:Default.isl\"", StringComparison.Ordinal);
        var polishIndex = Iss.IndexOf("Name: \"polish\"; MessagesFile: \"compiler:Languages\\Polish.isl\"", StringComparison.Ordinal);

        Assert.True(englishIndex >= 0, "Missing English language entry in [Languages].");
        Assert.True(polishIndex > englishIndex, "English must come first as default, followed by Polish.");
    }

    [Fact]
    public void Installer_defines_every_custom_message_in_both_english_and_polish()
    {
        var customSectionStart = Iss.IndexOf("[CustomMessages]", StringComparison.Ordinal);
        Assert.True(customSectionStart >= 0, "Missing [CustomMessages] section.");
        var customSectionEnd = Iss.IndexOf("\n[", customSectionStart + 1, StringComparison.Ordinal);
        var customSection = customSectionEnd >= 0 ? Iss[customSectionStart..customSectionEnd] : Iss[customSectionStart..];

        var englishMessages = new Dictionary<string, string>(StringComparer.Ordinal);
        var polishMessages = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in CustomMessageRegex().Matches(customSection))
        {
            var lang = match.Groups["lang"].Value;
            var key = match.Groups["key"].Value;
            var value = match.Groups["value"].Value;

            if (lang == "english")
            {
                englishMessages[key] = value;
            }
            else if (lang == "polish")
            {
                polishMessages[key] = value;
            }
        }

        Assert.NotEmpty(englishMessages);

        var missingInPolish = englishMessages.Keys.Except(polishMessages.Keys, StringComparer.Ordinal).OrderBy(k => k).ToArray();
        Assert.True(missingInPolish.Length == 0, $"Missing Polish custom messages: {string.Join(", ", missingInPolish)}");

        var missingInEnglish = polishMessages.Keys.Except(englishMessages.Keys, StringComparer.Ordinal).OrderBy(k => k).ToArray();
        Assert.True(missingInEnglish.Length == 0, $"Missing English custom messages: {string.Join(", ", missingInEnglish)}");

        foreach (var (key, value) in englishMessages)
        {
            Assert.False(string.IsNullOrWhiteSpace(value), $"Empty English custom message '{key}'.");
            Assert.False(string.IsNullOrWhiteSpace(polishMessages[key]), $"Empty Polish custom message '{key}'.");
        }

        var referencedKeys = CustomMessageReferenceRegex()
            .Matches(Iss)
            .Select(m => m.Groups["key"].Value)
            .Distinct(StringComparer.Ordinal);
        foreach (var key in referencedKeys)
        {
            Assert.True(englishMessages.ContainsKey(key), $"Referenced custom message '{{cm:{key}}}' is missing in English.");
            Assert.True(polishMessages.ContainsKey(key), $"Referenced custom message '{{cm:{key}}}' is missing in Polish.");
        }
    }

    [Fact]
    public void Installer_passes_active_language_to_first_run_script_and_script_translates_warnings()
    {
        Assert.Contains("'-Language ' + ActiveLanguage", Iss.Replace("' -Language ' + ActiveLanguage", "'-Language ' + ActiveLanguage", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("[string]$Language", FirstRun, StringComparison.Ordinal);

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var tempDirectory = Path.Combine(Path.GetTempPath(), "musicsync-installer-i18n-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            var settingsPath = Path.Combine(tempDirectory, "appsettings.Local.json");
            var fakeExecutable = Path.Combine(tempDirectory, "MusicSyncServer.exe");
            File.WriteAllText(fakeExecutable, string.Empty);
            File.WriteAllText(settingsPath, "[]");

            var (_, enOut, _) = RunScriptCapture(
                "-ExecutablePath", fakeExecutable,
                "-SettingsPath", settingsPath,
                "-Language", "english",
                "-SkipAutostart",
                "-SkipLaunch");
            Assert.Contains("does not contain a JSON object", enOut, StringComparison.Ordinal);

            var (_, plOut, _) = RunScriptCapture(
                "-ExecutablePath", fakeExecutable,
                "-SettingsPath", settingsPath,
                "-Language", "polish",
                "-SkipAutostart",
                "-SkipLaunch");
            Assert.Contains("nie zawiera obiektu JSON", plOut, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    private static int RunScript(params string[] scriptArguments) =>
        RunScriptCapture(scriptArguments).ExitCode;

    private static (int ExitCode, string StdOut, string StdErr) RunScriptCapture(params string[] scriptArguments)
    {
        var powershell = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");
        Assert.True(File.Exists(powershell), $"Brak {powershell}");

        var startInfo = new ProcessStartInfo
        {
            FileName = powershell,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(FirstRunPath);
        foreach (var argument in scriptArguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Nie uruchomiono PowerShell.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();

        // Exit code 2 means "tray app did not signal in time" (-SignalOnly); above 100000 is a port (-GetPort);
        // any other non-zero code is a script failure.
        Assert.True(
            process.ExitCode is 0 or 2 or > 100000,
            $"Skrypt pierwszego uruchomienia zwrócił {process.ExitCode}.\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
        return (process.ExitCode, stdout, stderr);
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

    [GeneratedRegex("^[A-HJ-NP-Z2-9]{4}(-[A-HJ-NP-Z2-9]{4}){5}$")]
    private static partial Regex ApiKeyRegex();

    [GeneratedRegex(@"^(?<lang>english|polish)\.(?<key>[A-Za-z0-9_]+)=(?<value>.*)$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex CustomMessageRegex();

    [GeneratedRegex(@"\{cm:(?<key>[A-Za-z0-9_]+)\}|CustomMessage\('(?<key>[A-Za-z0-9_]+)'\)", RegexOptions.CultureInvariant)]
    private static partial Regex CustomMessageReferenceRegex();
}
