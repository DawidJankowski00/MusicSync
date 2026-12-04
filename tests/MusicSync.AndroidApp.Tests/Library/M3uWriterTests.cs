using System.Text;
using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp.Tests.Library;

public sealed class M3uWriterTests
{
    [Fact]
    public void Format_builds_EXTM3U_with_EXTINF_and_relative_All_forward_slash_paths()
    {
        var tracks = new[]
        {
            new LibraryTrackEntry("t1", "Żółć - Łąka.mp3", "Łąka", ["Żółć", "Gość"], DurationSeconds: 215),
            new LibraryTrackEntry("t2", "Unknown - Duration.mp3", "Duration", ["Unknown"], DurationSeconds: null)
        };

        var m3u = M3uWriter.Format(tracks);

        const string expected =
            "#EXTM3U\n" +
            "#EXTINF:215,Żółć, Gość - Łąka\n" +
            "All/Żółć - Łąka.mp3\n" +
            "#EXTINF:-1,Unknown - Duration\n" +
            "All/Unknown - Duration.mp3\n";

        Assert.Equal(expected, m3u);
    }

    [Fact]
    public void FormatForPlaylist_preserves_playlist_order_and_skips_missing_tracks()
    {
        var index = new LibraryIndex();
        index.UpsertTrack(new LibraryTrackEntry("t1", "One.mp3", "One", ["A"], DurationSeconds: 100));
        index.UpsertTrack(new LibraryTrackEntry("t2", "Two.mp3", "Two", ["B"], DurationSeconds: 200));

        var m3u = M3uWriter.FormatForPlaylist(index, ["t2", "missing", "t1"]);

        Assert.Equal(
            "#EXTM3U\n#EXTINF:200,B - Two\nAll/Two.mp3\n#EXTINF:100,A - One\nAll/One.mp3\n",
            m3u);
    }

    [Fact]
    public void BuildPlaylistFileName_and_EncodeUtf8_produce_safe_filenames_and_bomless_utf8()
    {
        Assert.Equal("Moja_ _ Playlista.m3u8", M3uWriter.BuildPlaylistFileName("Moja: / Playlista?"));
        Assert.Equal("Playlista.m3u8", M3uWriter.BuildPlaylistFileName("   "));

        var bytes = M3uWriter.EncodeUtf8("#EXTM3U\n#EXTINF:10,Żółć\nAll/Żółć.mp3\n");

        // Brak BOM UTF-8 (EF BB BF).
        Assert.NotEqual([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Contains("Żółć", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void Format_strips_newlines_from_metadata_to_prevent_m3u_directive_injection()
    {
        var tracks = new[]
        {
            new LibraryTrackEntry("t1", "Song.mp3", "Title\r\n#EXT-X-FAKE", ["Artist\nLine"], DurationSeconds: 120)
        };

        var m3u = M3uWriter.Format(tracks);
        var lines = m3u.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(3, lines.Length);
        Assert.Equal("#EXTM3U", lines[0]);
        Assert.Equal("#EXTINF:120,Artist Line - Title  #EXT-X-FAKE", lines[1]);
        Assert.Equal("All/Song.mp3", lines[2]);
    }

    [Fact]
    public void BuildPlaylistFileName_disambiguates_same_name_playlists_with_different_urls()
    {
        const string url1 = "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC";
        const string url2 = "https://open.spotify.com/playlist/37i9dQZF1DX4WYpdgoIcn6";

        var first = M3uWriter.BuildPlaylistFileName("Chill", url1);
        var second = M3uWriter.BuildPlaylistFileName("Chill", url2, [first]);
        var secondCaseCollision = M3uWriter.BuildPlaylistFileName("Chill", url2, [first.ToLowerInvariant()]);

        Assert.Equal("Chill.m3u8", first);
        Assert.StartsWith("Chill (", second, StringComparison.Ordinal);
        Assert.EndsWith(".m3u8", second, StringComparison.Ordinal);
        Assert.False(string.Equals(first, second, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(second, secondCaseCollision);
    }

    [Fact]
    public void ResolvePlaylistFileName_avoids_other_playlists_and_supports_rename_tracking()
    {
        const string url1 = "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC";
        const string url2 = "https://open.spotify.com/playlist/37i9dQZF1DX4WYpdgoIcn6";

        var index = new LibraryIndex();
        var fileForFirst = M3uWriter.ResolvePlaylistFileName(index, url1, "Chill");
        index.UpsertPlaylist(new SyncedPlaylistEntry(url1, "Chill", ["t1"], FileName: fileForFirst));

        var fileForSecond = M3uWriter.ResolvePlaylistFileName(index, url2, "Chill");
        index.UpsertPlaylist(new SyncedPlaylistEntry(url2, "Chill", ["t2"], FileName: fileForSecond));

        Assert.Equal("Chill.m3u8", fileForFirst);
        Assert.False(string.Equals("Chill.m3u8", fileForSecond, StringComparison.OrdinalIgnoreCase));
        Assert.EndsWith(".m3u8", fileForSecond, StringComparison.Ordinal);

        // Własny plik pierwszej playlisty nie koliduje sam ze sobą.
        Assert.Equal("Chill.m3u8", M3uWriter.ResolvePlaylistFileName(index, url1, "Chill"));

        // Przy zmianie nazwy w Spotify nowy plik dostaje nową nazwę, a stary jest nadal w indeksie.
        Assert.Equal("Chill Renamed.m3u8", M3uWriter.ResolvePlaylistFileName(index, url1, "Chill Renamed"));
        Assert.Equal("Chill.m3u8", index.FindPlaylistByUrl(url1)!.FileName);
    }
}
