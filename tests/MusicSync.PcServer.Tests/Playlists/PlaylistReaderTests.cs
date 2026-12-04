using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Tests.Playlists;

public sealed class PlaylistReaderTests
{
    [Fact]
    public async Task ReadAsync_runs_spotdl_save_without_lyrics_and_returns_ordered_snapshot()
    {
        using var fake = new FakeSpotdl(FakeSpotdl.Mode.WriteFixture);
        var reader = CreateReader(fake);

        var snapshot = await reader.ReadAsync(SpotdlSaveFixtures.PlaylistUrl);

        Assert.Equal("Moja playlista nr 1", snapshot.Name);
        Assert.Equal(
            [SpotdlSaveFixtures.FirstId, SpotdlSaveFixtures.SecondId, SpotdlSaveFixtures.ThirdId],
            snapshot.Tracks.Select(t => t.TrackId));
        Assert.Equal("Utwór Trzeci (Łąka Mix)", snapshot.Tracks[2].Title);

        var args = fake.ReadArgs();
        Assert.Equal("save", args[0]);
        Assert.Equal(SpotdlSaveFixtures.PlaylistUrl, args[1]);
        Assert.Equal("--save-file", args[2]);
        Assert.EndsWith("playlist.spotdl", args[3], StringComparison.Ordinal);
        // Puste --lyrics wyłącza szukanie tekstów (bez tego save odpytuje Genius/Musixmatch dla każdego utworu).
        Assert.Equal("--lyrics", args[^1]);
        // Folder tymczasowy z plikiem .spotdl jest sprzątany.
        Assert.False(Directory.Exists(Path.GetDirectoryName(args[3])));
    }

    [Fact]
    public async Task ReadAsync_turns_unavailable_playlist_into_readable_polish_message()
    {
        using var fake = new FakeSpotdl(FakeSpotdl.Mode.FailUnavailable);
        var reader = CreateReader(fake);

        var ex = await Assert.ThrowsAsync<PlaylistReadException>(() => reader.ReadAsync(SpotdlSaveFixtures.PlaylistUrl));

        Assert.StartsWith("Spotify nie udostępnia tej playlisty", ex.Message, StringComparison.Ordinal);
        Assert.Contains("make sure it is public.", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadAsync_fails_when_spotdl_exits_without_writing_the_file()
    {
        using var fake = new FakeSpotdl(FakeSpotdl.Mode.ExitZeroWithoutFile);
        var reader = CreateReader(fake);

        var ex = await Assert.ThrowsAsync<PlaylistReadException>(() => reader.ReadAsync(SpotdlSaveFixtures.PlaylistUrl));

        Assert.Contains("Processing query: x", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadAsync_stops_spotdl_after_read_timeout()
    {
        using var fake = new FakeSpotdl(FakeSpotdl.Mode.Hang);
        var reader = CreateReader(fake, new PlaylistSnapshotOptions { ReadTimeoutMinutes = 2.0 / 60 });
        var started = DateTime.UtcNow;

        var ex = await Assert.ThrowsAsync<PlaylistReadException>(() => reader.ReadAsync(SpotdlSaveFixtures.PlaylistUrl));

        Assert.Contains("przekroczył", ex.Message, StringComparison.Ordinal);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(30), "spotdl nie został zatrzymany po limicie czasu");
    }

    [Fact]
    public async Task ReadAsync_reports_missing_spotdl_program()
    {
        var reader = new PlaylistReader(
            new SpotDlProviderOptions { ExecutablePath = "musicsync-no-such-spotdl-" + Guid.NewGuid().ToString("N") },
            new PlaylistSnapshotOptions(),
            new ProcessRunner());

        var ex = await Assert.ThrowsAsync<PlaylistReadException>(() => reader.ReadAsync(SpotdlSaveFixtures.PlaylistUrl));

        Assert.Contains("pip install spotdl", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildArguments_passes_configured_ffmpeg()
    {
        var reader = new PlaylistReader(
            new SpotDlProviderOptions { FfmpegPath = @"C:\tools\ffmpeg.exe" },
            new PlaylistSnapshotOptions(),
            new ProcessRunner());

        Assert.Equal(
            ["save", SpotdlSaveFixtures.PlaylistUrl, "--save-file", "x.spotdl", "--ffmpeg", @"C:\tools\ffmpeg.exe", "--lyrics"],
            reader.BuildArguments(SpotdlSaveFixtures.PlaylistUrl, "x.spotdl"));
    }

    [Fact]
    public void DescribeFailure_joins_wrapped_exception_line_from_real_spotdl_output()
    {
        var message = PlaylistReader.DescribeFailure(SpotdlSaveFixtures.UnavailablePlaylistOutput, 1);

        Assert.Contains(
            "(spotDL: SpotifyException: Playlist not available or not accessible, make sure it is public.)",
            message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeFailure_uses_last_line_or_exit_code_when_there_is_no_exception()
    {
        Assert.Equal(
            "spotDL nie odczytał playlisty (kod 2): ostatnia linia",
            PlaylistReader.DescribeFailure(["pierwsza", "ostatnia linia", "   "], 2));
        Assert.Equal("spotDL zakończył się kodem 3 bez komunikatu.", PlaylistReader.DescribeFailure([], 3));
    }

    private static PlaylistReader CreateReader(FakeSpotdl fake, PlaylistSnapshotOptions? options = null) =>
        new(
            new SpotDlProviderOptions { ExecutablePath = "powershell.exe", PrefixArguments = fake.PrefixArguments },
            options ?? new PlaylistSnapshotOptions(),
            new ProcessRunner());
}
