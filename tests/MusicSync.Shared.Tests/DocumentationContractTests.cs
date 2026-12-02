using System.Text.Json;
using System.Text.RegularExpressions;

namespace MusicSync.Shared.Tests;

/// <summary>
/// Sprawdza, czy wszystkie przykłady JSON DTO w <c>docs/ARCHITECTURE.md</c> deserializują się
/// bezbłędnie za pomocą wspólnego kontraktu <see cref="MusicSyncJson.Options"/>.
/// </summary>
public sealed partial class DocumentationContractTests
{
    private static readonly string ArchitectureDocPath =
        Path.Combine(FindRepositoryRoot(), "docs", "ARCHITECTURE.md");

    [Fact]
    public void Architecture_HealthResponse_example_matches_shared_dto_contract()
    {
        var dto = DeserializeExample<HealthResponse>("HealthResponse");
        Assert.False(string.IsNullOrWhiteSpace(dto.ServerVersion));
    }

    [Fact]
    public void Architecture_CreateJobRequest_example_matches_shared_dto_contract()
    {
        var dto = DeserializeExample<CreateJobRequest>("CreateJobRequest");
        Assert.False(string.IsNullOrWhiteSpace(dto.Url));
        Assert.True(Enum.IsDefined(dto.Engine));
        Assert.False(string.IsNullOrWhiteSpace(dto.AudioFormat));
    }

    [Fact]
    public void Architecture_JobStatusResponse_example_matches_shared_dto_contract()
    {
        var dto = DeserializeExample<JobStatusResponse>("JobStatusResponse");
        Assert.NotEqual(Guid.Empty, dto.JobId);
        Assert.True(Enum.IsDefined(dto.Status));
        Assert.NotEmpty(dto.Files);
    }

    [Fact]
    public void Architecture_TrackFileDto_example_matches_shared_dto_contract()
    {
        var dto = DeserializeExample<TrackFileDto>("TrackFileDto");
        Assert.False(string.IsNullOrWhiteSpace(dto.FileName));
        Assert.True(dto.SizeBytes > 0);
        Assert.Equal(64, dto.Sha256.Length);
    }

    private static T DeserializeExample<T>(string markerName)
    {
        Assert.True(File.Exists(ArchitectureDocPath), $"Brak pliku: {ArchitectureDocPath}");
        var markdown = File.ReadAllText(ArchitectureDocPath);

        var pattern = $@"<!--\s*dto:{Regex.Escape(markerName)}\s*-->\s*```json\s*(?<json>\{{.*?\}})\s*```";
        var match = Regex.Match(markdown, pattern, RegexOptions.Singleline | RegexOptions.CultureInvariant);
        Assert.True(match.Success, $"Brak bloku <!-- dto:{markerName} --> w docs/ARCHITECTURE.md.");

        var deserialized = JsonSerializer.Deserialize<T>(match.Groups["json"].Value, MusicSyncJson.Options);
        Assert.NotNull(deserialized);
        return deserialized!;
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "MusicSync.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not find repository root containing MusicSync.sln.");
    }
}
