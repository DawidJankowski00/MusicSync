using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using MusicSync.PcServer.Configuration;
using MusicSync.PcServer.Services;
using MusicSync.PcTray.Forms;
using MusicSync.PcTray.Hosting;
using MusicSync.PcTray.ViewModels;
using MusicSync.Shared;

namespace MusicSync.PcTray.Tests;

/// <summary>The firewall rule follows the server port. No test starts netsh or an administrator prompt.</summary>
public sealed class FirewallRuleTests : IDisposable
{
    private const string Exe = @"C:\Program Files\MusicSync Server\MusicSyncServer.exe";

    private readonly UiCultureScope _culture = new("en-US");
    private readonly TempDirectory _dir = new("musicsync-firewall-");
    private readonly FakeReader _reader = new();
    private readonly FakeProcesses _processes = new();
    private readonly ServerSettingsStore _store;

    public FirewallRuleTests()
    {
        _store = new ServerSettingsStore(_dir.Combine("appsettings.Local.json"));
        _store.Save(new ServerSettings("SAME-KEY1-SAME-KEY2", 5222));
    }

    public void Dispose()
    {
        _dir.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public void The_rule_is_replaced_for_this_program_and_the_local_network_only()
    {
        Assert.Equal(
            [
                "advfirewall|firewall|delete|rule|name=MusicSync Server (TCP 5222)",
                "advfirewall|firewall|delete|rule|name=MusicSync Server (TCP)",
                "advfirewall|firewall|add|rule|name=MusicSync Server (TCP)|dir=in|action=allow|" +
                $"program={Exe}|enable=yes|profile=private,public|protocol=TCP|localport=5333|remoteip=LocalSubnet|" +
                "description=MusicSync Server - API for phone"
            ],
            FirewallRule.BuildCommands(5333, Exe).Select(command => string.Join('|', command)));
    }

    [Fact]
    public void The_app_asks_windows_for_administrator_rights_with_an_exact_command_line()
    {
        var start = FirewallPortUpdater.CreateStartInfo(5333, Exe);

        Assert.Equal((Exe, "--set-firewall-port 5333", "runas", true), (start.FileName, start.Arguments, start.Verb, start.UseShellExecute));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    public void The_elevated_copy_runs_all_commands_and_reports_the_result_of_adding_the_rule(int addExitCode, int expected)
    {
        var commands = new List<IReadOnlyList<string>>();

        var handled = FirewallRule.TryRunElevated(
            ["--set-firewall-port", "5333"],
            Exe,
            command =>
            {
                commands.Add(command);
                // netsh fails when there is no rule to delete.
                return command.Contains("delete") ? 1 : addExitCode;
            },
            out var exitCode);

        Assert.True(handled);
        Assert.Equal(expected, exitCode);
        Assert.Equal(3, commands.Count);
    }

    [Theory]
    [InlineData("--set-firewall-port")]
    [InlineData("--set-firewall-port", "0")]
    [InlineData("--set-firewall-port", "65536")]
    [InlineData("--set-firewall-port", "5333 protocol=any")]
    [InlineData("--set-firewall-port", "5333", "extra")]
    public void A_wrong_argument_of_the_elevated_copy_changes_nothing(params string[] args)
    {
        var handled = FirewallRule.TryRunElevated(args, Exe, _ => throw new InvalidOperationException("netsh"), out var exitCode);

        Assert.True(handled);
        Assert.NotEqual(0, exitCode);
    }

    [Theory]
    [InlineData]
    [InlineData("--autostart")]
    [InlineData("--updated")]
    public void A_normal_start_does_not_touch_the_firewall(params string[] args) =>
        Assert.False(FirewallRule.TryRunElevated(args, Exe, _ => throw new InvalidOperationException("netsh"), out _));

    [Theory]
    [InlineData(true, Exe, "5333", FirewallPortState.Open)]
    [InlineData(true, Exe, "5222, 5333", FirewallPortState.Open)]
    [InlineData(true, Exe, "*", FirewallPortState.Open)]
    [InlineData(true, Exe, "5222", FirewallPortState.OtherPort)]
    [InlineData(false, Exe, "5333", FirewallPortState.Unknown)]
    [InlineData(true, @"D:\Other\MusicSyncServer.exe", "5333", FirewallPortState.Unknown)]
    [InlineData(true, null, null, FirewallPortState.Unknown)]
    public void The_state_of_the_rule_is_read_for_this_program(bool enabled, string? application, string? ports, FirewallPortState expected) =>
        Assert.Equal(expected, WindowsFirewallRuleReader.Evaluate(enabled, application, ports, 5333, Exe));

    [Fact]
    public void Reading_the_real_firewall_never_throws() =>
        Assert.Equal(FirewallPortState.Unknown, new WindowsFirewallRuleReader().GetState(5333, _dir.Combine("nothing.exe")));

    [Fact]
    public void Another_port_updates_the_rule_and_closes_the_window() => RunOnSta(async form =>
    {
        form.ViewModel.PortText = "5333";

        await form.Window.ClickSaveAsync();

        Assert.Contains("port 5333", Assert.Single(form.Questions), StringComparison.Ordinal);
        Assert.Equal("--set-firewall-port 5333", Assert.Single(_processes.Started).Arguments);
        Assert.Equal(DialogResult.OK, form.Window.DialogResult);
        Assert.True(form.Window.NeedsServerRestart);
        Assert.Null(form.ViewModel.FirewallWarning);
    });

    [Theory]
    [InlineData("no", "was not changed")]
    [InlineData("declined", "was not changed")]
    [InlineData("failed", "could not be changed")]
    [InlineData("error", "could not be changed")]
    public void When_the_rule_is_not_updated_the_window_says_so_and_saving_again_retries(string how, string expected) => RunOnSta(async form =>
    {
        form.Answer = how != "no";
        _processes.ExitCode = how == "failed" ? 1 : 0;
        _processes.Throw = how switch
        {
            "declined" => new Win32Exception(1223),
            "error" => new Win32Exception(5),
            _ => null
        };
        form.ViewModel.PortText = "5333";

        await form.Window.ClickSaveAsync();

        // The settings are saved and need a restart, whatever the user does with the window now.
        Assert.Equal(5333, _store.Load().Port);
        Assert.True(form.Window.NeedsServerRestart);
        Assert.Equal(DialogResult.None, form.Window.DialogResult);
        Assert.True(form.Window.Enabled);
        Assert.Contains(expected, form.Window.GlobalWarningText, StringComparison.Ordinal);
        Assert.Contains("phones may not connect on port 5333", form.Window.GlobalWarningText, StringComparison.Ordinal);

        form.Answer = true;
        _processes.Throw = null;
        _processes.ExitCode = 0;
        await form.Window.ClickSaveAsync();

        Assert.Equal(2, form.Questions.Count);
        Assert.Equal(DialogResult.OK, form.Window.DialogResult);
        Assert.True(form.Window.NeedsServerRestart);
        Assert.Null(form.ViewModel.FirewallWarning);
    });

    [Theory]
    [InlineData(FirewallPortState.Open, "5333", 0)]
    [InlineData(FirewallPortState.Unknown, "5222", 0)]
    [InlineData(FirewallPortState.Unknown, "5333", 1)]
    [InlineData(FirewallPortState.OtherPort, "5222", 1)]
    public void The_question_comes_only_when_the_rule_is_wrong_or_the_port_changed(FirewallPortState state, string port, int questions) => RunOnSta(async form =>
    {
        _reader.State = state;
        form.ViewModel.PortText = port;

        await form.Window.ClickSaveAsync();

        Assert.Equal(questions, form.Questions.Count);
        Assert.Equal(DialogResult.OK, form.Window.DialogResult);
    });

    private void RunOnSta(Func<TestForm, Task> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            using var culture = new UiCultureScope("en-US");
            try
            {
                using var form = new TestForm(_store, new FirewallPortUpdater(_reader, _processes, Exe));
                var run = test(form);
                while (!run.IsCompleted)
                {
                    Application.DoEvents();
                    Thread.Sleep(5);
                }

                run.GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private sealed class TestForm : IDisposable
    {
        public TestForm(ServerSettingsStore store, FirewallPortUpdater firewall)
        {
            ViewModel = new ConfigurationViewModel(
                store,
                new AutostartManager(new NoRunKeys(), Exe),
                new StoppedHost(),
                new OneNetwork(),
                new NoDiagnostics())
            {
                Firewall = firewall
            };
            Window = new ConfigurationForm(ViewModel);
            Window.ConfirmFirewallUpdate = text =>
            {
                Questions.Add(text);
                return Answer;
            };
        }

        public ConfigurationViewModel ViewModel { get; }

        public ConfigurationForm Window { get; }

        public List<string> Questions { get; } = [];

        public bool Answer { get; set; } = true;

        public void Dispose()
        {
            Window.Dispose();
            ViewModel.Dispose();
        }
    }

    private sealed class FakeReader : IFirewallRuleReader
    {
        public FirewallPortState State { get; set; } = FirewallPortState.Unknown;

        public FirewallPortState GetState(int port, string programPath) => State;
    }

    private sealed class FakeProcesses : IWaitingProcessStarter
    {
        public List<ProcessStartInfo> Started { get; } = [];

        public int ExitCode { get; set; }

        public Exception? Throw { get; set; }

        public int Run(ProcessStartInfo startInfo)
        {
            Started.Add(startInfo);
            return Throw is null ? ExitCode : throw Throw;
        }
    }

    private sealed class NoRunKeys : IRunKeyStore
    {
        public string? GetValue(string name) => null;

        public void SetValue(string name, string value)
        {
        }

        public void DeleteValue(string name)
        {
        }
    }

    private sealed class StoppedHost : IServerHostStatusSource
    {
        public ServerHostStatus Status => ServerHostStatus.Stopped;

        public event Action<ServerHostStatus>? StatusChanged
        {
            add { }
            remove { }
        }
    }

    private sealed class OneNetwork : INetworkInterfaceProvider
    {
        public IReadOnlyList<NetworkInterfaceSnapshot> GetInterfaces() =>
        [
            new("Wi-Fi", "Test Wi-Fi", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, [IPAddress.Parse("192.0.2.44")])
        ];
    }

    private sealed class NoDiagnostics : IServerDiagnosticsClient
    {
        public Task<HealthResponse> GetHealthAsync(Uri baseUri, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ToolUpdateStatus> StartToolUpdateAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ToolUpdateStatus> GetToolUpdateStatusAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
