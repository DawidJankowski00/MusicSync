using MusicSync.PcServer.Endpoints.Health;

namespace MusicSync.PcServer.Tests.Health;

public sealed class ServerVersionInfoTests
{
    [Fact]
    public void Version_is_not_empty()
    {
        Assert.False(string.IsNullOrWhiteSpace(ServerVersionInfo.Current));
    }

    [Fact]
    public void Version_does_not_contain_build_metadata_from_source_link()
    {
        // SDK dokleja "+<sha>" do AssemblyInformationalVersion; klient nie potrzebuje numeru commita.
        Assert.DoesNotContain('+', ServerVersionInfo.Current);
    }

    [Fact]
    public void Version_starts_with_assembly_version()
    {
        var assemblyVersion = typeof(ServerVersionInfo).Assembly.GetName().Version;
        Assert.NotNull(assemblyVersion);
        Assert.StartsWith($"{assemblyVersion.Major}.{assemblyVersion.Minor}", ServerVersionInfo.Current);
    }
}
