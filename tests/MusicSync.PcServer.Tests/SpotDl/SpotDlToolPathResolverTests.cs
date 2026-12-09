using MusicSync.PcServer.Providers;

namespace MusicSync.PcServer.Tests.SpotDl;

public sealed class SpotDlToolPathResolverTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "musicsync-tool-paths-" + Guid.NewGuid().ToString("N"));

    private string ToolsDirectory => Path.Combine(_root, "tools");

    public SpotDlToolPathResolverTests()
    {
        Directory.CreateDirectory(ToolsDirectory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Resolve_picks_up_tools_added_after_the_first_call()
    {
        var resolver = new SpotDlToolPathResolver(new SpotDlProviderOptions(), ToolsDirectory);

        var before = resolver.Resolve();

        Assert.Equal("spotdl", before.ExecutablePath);
        Assert.Null(before.FfmpegPath);

        var spotDl = Path.Combine(ToolsDirectory, "spotdl.exe");
        File.WriteAllText(spotDl, string.Empty);
        var ffmpeg = Path.Combine(ToolsDirectory, "ffmpeg", "bin", "ffmpeg.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(ffmpeg)!);
        File.WriteAllText(ffmpeg, string.Empty);

        var after = resolver.Resolve();

        Assert.Equal(spotDl, after.ExecutablePath);
        Assert.Equal(ffmpeg, after.FfmpegPath);
    }

    [Fact]
    public void Resolve_prefers_explicit_paths_from_the_SpotDl_section()
    {
        File.WriteAllText(Path.Combine(ToolsDirectory, "spotdl.exe"), string.Empty);
        File.WriteAllText(Path.Combine(ToolsDirectory, "ffmpeg.exe"), string.Empty);
        var options = new SpotDlProviderOptions
        {
            ExecutablePath = "custom-spotdl.exe",
            FfmpegPath = "custom-ffmpeg.exe"
        };

        var paths = new SpotDlToolPathResolver(options, ToolsDirectory).Resolve();

        Assert.Equal("custom-spotdl.exe", paths.ExecutablePath);
        Assert.Equal("custom-ffmpeg.exe", paths.FfmpegPath);
    }

    [Fact]
    public void Explicit_spotdl_name_wins_even_when_the_tools_copy_exists()
    {
        File.WriteAllText(Path.Combine(ToolsDirectory, "spotdl.exe"), string.Empty);
        var options = new SpotDlProviderOptions();

        var paths = new SpotDlToolPathResolver(options, ToolsDirectory, executablePathIsExplicit: true).Resolve();

        Assert.Equal("spotdl", paths.ExecutablePath);
    }
}
