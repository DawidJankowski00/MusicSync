using System.Text.Json;

namespace MusicSync.Shared.Tests;

/// <summary>Sprawdza, że enumy kontraktu są tekstem camelCase i że nie da się ich zapisać liczbą.</summary>
public sealed class JsonOptionsTests
{
    [Theory]
    [InlineData(DownloadEngine.SpotDl, "\"spotDl\"")]
    [InlineData(DownloadEngine.SpotifyDirect, "\"spotifyDirect\"")]
    [InlineData(JobStatus.Queued, "\"queued\"")]
    [InlineData(JobStatus.Running, "\"running\"")]
    [InlineData(JobStatus.Completed, "\"completed\"")]
    [InlineData(JobStatus.PartiallyCompleted, "\"partiallyCompleted\"")]
    [InlineData(JobStatus.Failed, "\"failed\"")]
    public void Enum_is_written_as_camelCase_text(Enum value, string expectedJson)
    {
        Assert.Equal(expectedJson, JsonSerializer.Serialize(value, value.GetType(), MusicSyncJson.Options));
    }

    [Theory]
    [InlineData(DownloadEngine.SpotifyDirect, "\"spotifyDirect\"")]
    [InlineData(JobStatus.PartiallyCompleted, "\"partiallyCompleted\"")]
    public void Enum_is_text_even_without_shared_options(Enum value, string expectedJson)
    {
        // Atrybut [JsonConverter] na enumie pilnuje kontraktu także w kodzie, który zapomni o MusicSyncJson.Options.
        Assert.Equal(expectedJson, JsonSerializer.Serialize(value, value.GetType()));
    }

    [Theory]
    [InlineData("\"spotDl\"")]
    [InlineData("\"SpotDl\"")]
    [InlineData("\"SPOTDL\"")]
    public void Enum_is_read_without_case_sensitivity(string json)
    {
        Assert.Equal(DownloadEngine.SpotDl, JsonSerializer.Deserialize<DownloadEngine>(json, MusicSyncJson.Options));
    }

    [Theory]
    [InlineData("\"spotDl\"")]
    [InlineData("\"SpotDl\"")]
    public void Enum_attribute_converter_reads_without_case_sensitivity(string json)
    {
        Assert.Equal(DownloadEngine.SpotDl, JsonSerializer.Deserialize<DownloadEngine>(json));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("99")]
    public void Enum_rejects_numbers(string json)
    {
        // Kontrakt ma być tekstowy: liczba ukryłaby zmianę kolejności wartości w enumie.
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<JobStatus>(json, MusicSyncJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<JobStatus>(json));
    }

    [Fact]
    public void Enum_with_attribute_converter_reports_unknown_name()
    {
        var exception = Assert.Throws<JsonException>(
            () => JsonSerializer.Deserialize<DownloadEngine>("\"broken\""));
        Assert.Contains("broken", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Enum_rejects_unknown_name()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<JobStatus>("\"broken\"", MusicSyncJson.Options));
    }

    [Fact]
    public void Enum_rejects_undefined_value_when_writing()
    {
        Assert.Throws<JsonException>(
            () => JsonSerializer.Serialize((JobStatus)42, MusicSyncJson.Options));
    }

    [Fact]
    public void CreateOptions_returns_independent_copy_of_shared_options()
    {
        var copy = MusicSyncJson.CreateOptions();

        Assert.NotSame(MusicSyncJson.Options, copy);
        Assert.Equal(
            JsonSerializer.Serialize(DownloadEngine.SpotifyDirect, MusicSyncJson.Options),
            JsonSerializer.Serialize(DownloadEngine.SpotifyDirect, copy));
    }
}
