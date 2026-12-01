using System.Text.Json;
using System.Text.Json.Serialization;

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

    [Theory]
    [InlineData("\"spotDl, spotifyDirect\"")]
    [InlineData("\"spotDl ,spotifyDirect\"")]
    [InlineData("\" spotDl\"")]
    [InlineData("\"spotDl \"")]
    public void Enum_rejects_lists_and_whitespace_with_and_without_shared_options(string json)
    {
        // Wbudowany JsonStringEnumConverter skleja "spotDl, spotifyDirect" w SpotifyDirect (0|1) –
        // kontrakt musi odrzucić taki tekst po obu ścieżkach.
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DownloadEngine>(json, MusicSyncJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DownloadEngine>(json));
    }

    [Theory]
    [InlineData("\"queued, running\"")]
    [InlineData("\" queued\"")]
    public void JobStatus_rejects_lists_and_whitespace_with_shared_options(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<JobStatus>(json, MusicSyncJson.Options));
    }

    [Fact]
    public void Shared_options_are_read_only()
    {
        // Zamrożone opcje chronią kontrakt przed modyfikacją w kodzie startowym konsumenta.
        // Test używa świeżej kopii, bo JsonSerializer sam zamraża opcje przy pierwszym użyciu.
        var options = MusicSyncJson.CreateReadOnlyOptions();

        Assert.Throws<InvalidOperationException>(
            () => options.Converters.Add(new JsonStringEnumConverter()));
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
