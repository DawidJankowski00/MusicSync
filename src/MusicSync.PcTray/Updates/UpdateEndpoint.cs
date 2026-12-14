namespace MusicSync.PcTray.Updates;

/// <summary>
/// Where update checks go. Normally the public GitHub API. The environment variable
/// <see cref="TestApiBaseVariable"/> may point to a fake release server on this computer (a loopback address only)
/// for a manual update test; any other value is ignored.
/// </summary>
public sealed record UpdateEndpoint(string ApiBase, Uri? TestOrigin)
{
    public const string TestApiBaseVariable = "MUSICSYNC_UPDATE_TEST_API";

    public static UpdateEndpoint Default { get; } = new(GitHubServerReleaseClient.DefaultApiBase, null);

    public bool IsTest => TestOrigin is not null;

    public static UpdateEndpoint FromEnvironment() =>
        Parse(Environment.GetEnvironmentVariable(TestApiBaseVariable));

    public static UpdateEndpoint Parse(string? testApiBase)
    {
        if (string.IsNullOrWhiteSpace(testApiBase) ||
            !Uri.TryCreate(testApiBase.Trim(), UriKind.Absolute, out var uri) ||
            !uri.IsLoopback ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return Default;
        }

        return new UpdateEndpoint(uri.GetLeftPart(UriPartial.Path).TrimEnd('/'), new Uri(uri.GetLeftPart(UriPartial.Authority)));
    }
}
