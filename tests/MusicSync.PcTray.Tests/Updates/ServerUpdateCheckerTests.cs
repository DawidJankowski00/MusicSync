using System.Reflection;
using System.Reflection.Emit;
using MusicSync.PcTray.Updates;

namespace MusicSync.PcTray.Tests.Updates;

public sealed class ServerUpdateCheckerTests
{
    private sealed class FixedSource(ReleaseLookup lookup) : IServerReleaseSource
    {
        public int Calls { get; private set; }

        public Task<ReleaseLookup> GetLatestAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(lookup);
        }
    }

    private sealed class ThrowingSource : IServerReleaseSource
    {
        public Task<ReleaseLookup> GetLatestAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("broken source");
    }

    private static ReleaseLookup Found(int major, int minor, int patch) =>
        new(ReleaseLookupStatus.Found, ReleaseSamples.Release() with { Version = new ReleaseVersion(major, minor, patch), Tag = $"v{major}.{minor}.{patch}" });

    [Theory]
    [InlineData(1, 3, 0, UpdateCheckStatus.UpdateAvailable)]
    [InlineData(1, 2, 1, UpdateCheckStatus.UpdateAvailable)]
    [InlineData(2, 0, 0, UpdateCheckStatus.UpdateAvailable)]
    [InlineData(1, 2, 0, UpdateCheckStatus.UpToDate)]
    [InlineData(1, 1, 9, UpdateCheckStatus.UpToDate)]
    public async Task Only_a_newer_release_is_offered(int major, int minor, int patch, UpdateCheckStatus expected)
    {
        var checker = new ServerUpdateChecker(new FixedSource(Found(major, minor, patch)), new ReleaseVersion(1, 2, 0));

        var result = await checker.CheckAsync();

        Assert.Equal(expected, result.Status);
        Assert.Equal(expected == UpdateCheckStatus.UpdateAvailable, result.IsUpdateAvailable);
    }

    [Fact]
    public async Task A_local_development_build_is_never_offered_an_update_and_does_not_ask_the_network()
    {
        var source = new FixedSource(Found(9, 9, 9));
        var checker = new ServerUpdateChecker(source, ReleaseVersion.Development);

        var result = await checker.CheckAsync();

        Assert.Equal(UpdateCheckStatus.DevelopmentBuild, result.Status);
        Assert.Equal(0, source.Calls);
    }

    [Theory]
    [InlineData(ReleaseLookupStatus.NoStableRelease, UpdateCheckStatus.NoStableRelease)]
    [InlineData(ReleaseLookupStatus.NotFound, UpdateCheckStatus.NotFound)]
    [InlineData(ReleaseLookupStatus.RateLimited, UpdateCheckStatus.RateLimited)]
    [InlineData(ReleaseLookupStatus.NetworkError, UpdateCheckStatus.NetworkError)]
    [InlineData(ReleaseLookupStatus.InvalidRelease, UpdateCheckStatus.InvalidRelease)]
    public async Task Lookup_failures_keep_their_reason(ReleaseLookupStatus lookup, UpdateCheckStatus expected)
    {
        var checker = new ServerUpdateChecker(new FixedSource(new ReleaseLookup(lookup, Detail: "x")), new ReleaseVersion(1, 2, 0));

        var result = await checker.CheckAsync();

        Assert.Equal(expected, result.Status);
        Assert.False(result.IsUpdateAvailable);
    }

    [Fact]
    public async Task A_broken_source_does_not_throw()
    {
        var checker = new ServerUpdateChecker(new ThrowingSource(), new ReleaseVersion(1, 2, 0));

        var result = await checker.CheckAsync();

        Assert.Equal(UpdateCheckStatus.NetworkError, result.Status);
        Assert.Equal("broken source", result.Detail);
    }

    [Theory]
    [InlineData("1.2.0", 1, 2, 0, false)]
    [InlineData("v1.2.0", 1, 2, 0, false)]
    [InlineData("1.2.0+0a8d7fe", 1, 2, 0, false)]
    [InlineData("1.2", 1, 2, 0, false)]
    [InlineData("v1.3.0-rc1", 1, 3, 0, true)]
    public void Versions_and_tags_parse(string text, int major, int minor, int patch, bool prerelease)
    {
        Assert.True(ReleaseVersion.TryParse(text, out var version, out var isPrerelease));
        Assert.Equal(new ReleaseVersion(major, minor, patch), version);
        Assert.Equal(prerelease, isPrerelease);
    }

    [Theory]
    [InlineData("1.2.0+0a8d7fe", 1, 2, 0)]
    [InlineData("0.0.0", 0, 0, 0)]
    public void The_running_version_comes_from_the_informational_version(string informational, int major, int minor, int patch)
    {
        var assembly = AssemblyWithInformationalVersion(informational);

        Assert.Equal(new ReleaseVersion(major, minor, patch), ReleaseVersion.FromAssembly(assembly));
    }

    private static Assembly AssemblyWithInformationalVersion(string informational)
    {
        var builder = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("VersionProbe" + Guid.NewGuid().ToString("N")), AssemblyBuilderAccess.Run);
        builder.SetCustomAttribute(new CustomAttributeBuilder(
            typeof(AssemblyInformationalVersionAttribute).GetConstructor([typeof(string)])!,
            [informational]));
        return builder;
    }
}
