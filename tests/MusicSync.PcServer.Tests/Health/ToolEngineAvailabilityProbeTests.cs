using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Endpoints.Health;
using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Tests.Health;

/// <summary>Domyślna dostępność silników raportowana przez /api/health.</summary>
public sealed class ToolEngineAvailabilityProbeTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(),
        "musicsync-health-tests-" + Guid.NewGuid().ToString("N"));

    private string ToolsDirectory => Path.Combine(_tempDirectory, "tools");

    public ToolEngineAvailabilityProbeTests()
    {
        Directory.CreateDirectory(ToolsDirectory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task SpotDl_is_available_when_all_three_tools_are_present()
    {
        CreateToolFile("yt-dlp.exe");
        CreateToolFile(Path.Combine("ffmpeg", "bin", "ffmpeg.exe"));
        CreateToolFile("spotdl.exe");
        var runner = new FakeToolProcessRunner();

        var availability = await CreateProbe(runner).GetAsync();

        Assert.True(availability.SpotDl);
        Assert.Equal(3, runner.Invocations.Count);
    }

    [Fact]
    public async Task SpotDl_is_unavailable_when_spotdl_is_missing()
    {
        CreateToolFile("yt-dlp.exe");
        CreateToolFile(Path.Combine("ffmpeg", "bin", "ffmpeg.exe"));

        var availability = await CreateProbe(new FakeToolProcessRunner()).GetAsync();

        Assert.False(availability.SpotDl);
    }

    [Fact]
    public async Task Missing_tools_are_reported_without_starting_processes()
    {
        var runner = new FakeToolProcessRunner();

        var availability = await CreateProbe(runner).GetAsync();

        Assert.False(availability.SpotDl);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task SpotifyDirect_availability_comes_from_local_configuration()
    {
        var probe = CreateProbe(new FakeToolProcessRunner(), spotifyDirectConfigured: true);

        var availability = await probe.GetAsync();

        Assert.True(availability.SpotifyDirect);
    }

    [Fact]
    public async Task Hanging_tool_probe_is_reported_as_unavailable_after_timeout()
    {
        CreateToolFile("yt-dlp.exe");
        CreateToolFile(Path.Combine("ffmpeg", "bin", "ffmpeg.exe"));
        CreateToolFile("spotdl.exe");
        var runner = new FakeToolProcessRunner { Hang = true };
        var probe = CreateProbe(runner, engineProbeTimeoutSeconds: 1);

        var availability = await probe.GetAsync();

        Assert.False(availability.SpotDl);
    }

    private ToolEngineAvailabilityProbe CreateProbe(
        IToolProcessRunner runner,
        bool spotifyDirectConfigured = false,
        int engineProbeTimeoutSeconds = 10)
    {
        var bootstrapper = new ToolBootstrapper(
            new HttpClient(),
            new ToolBootstrapperOptions
            {
                ToolsDirectory = ToolsDirectory,
                SearchPath = false,
                PathDirectories = []
            },
            runner);

        var options = Options.Create(new ServerOptions
        {
            SpotifyDirectConfigured = spotifyDirectConfigured,
            EngineProbeTimeoutSeconds = engineProbeTimeoutSeconds
        });

        return new ToolEngineAvailabilityProbe(bootstrapper, options, NullLogger<ToolEngineAvailabilityProbe>.Instance);
    }

    private void CreateToolFile(string relativePath)
    {
        var path = Path.Combine(ToolsDirectory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "fake tool");
    }

    private sealed class FakeToolProcessRunner : IToolProcessRunner
    {
        public List<string> Invocations { get; } = [];

        public bool Hang { get; init; }

        public async Task<ToolProcessOutput> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory = null,
            CancellationToken cancellationToken = default)
        {
            Invocations.Add(fileName);
            if (Hang)
            {
                // Narzędzie odpowiada po 5 s - bez limitu czasu test czekałby na nie i zgłosiłby silnik jako dostępny.
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            }

            return new ToolProcessOutput(0, "1.0.0", string.Empty);
        }
    }
}
