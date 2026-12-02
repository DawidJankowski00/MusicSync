using MusicSync.AndroidApp.Media;

namespace MusicSync.AndroidApp.Tests;

/// <summary>
/// Sanityzacja nazw przed zapisem do MediaStore: bezpieczne nazwy folderów i plików bez zależności od Androida.
/// </summary>
public sealed class MediaStoreNamesTests
{
    [Theory]
    [InlineData("Chill", "Chill")]
    [InlineData("  Chill  ", "Chill")]
    [InlineData("Łódź Mix", "Łódź Mix")]
    [InlineData("...Chill...", "Chill")]
    [InlineData("..", "Playlista")]
    [InlineData("", "Playlista")]
    [InlineData("   ", "Playlista")]
    [InlineData("<|>", "Playlista")]
    [InlineData(null, "Playlista")]
    public void Folder_name_is_safe_for_media_store(string? input, string expected)
    {
        Assert.Equal(expected, MediaStoreNames.SanitizeFolderName(input));
    }

    [Theory]
    [InlineData("a/b", "a_b")]
    [InlineData("a\\b", "a_b")]
    [InlineData("a:b?c*d", "a_b_c_d")]
    [InlineData("AC/DC", "AC_DC")]
    [InlineData("a..b", "a..b")]
    public void Folder_name_replaces_invalid_characters(string input, string expected)
    {
        Assert.Equal(expected, MediaStoreNames.SanitizeFolderName(input));
    }

    [Fact]
    public void Folder_name_cannot_escape_the_library_directory()
    {
        var folder = MediaStoreNames.SanitizeFolderName("../../etc");

        Assert.DoesNotContain("/", folder);
        Assert.DoesNotContain("\\", folder);
        Assert.DoesNotContain("..", folder);
        Assert.Equal("etc", folder);
    }

    [Fact]
    public void Folder_name_does_not_split_emoji_when_truncating()
    {
        var input = new string('a', MediaStoreNames.MaxFolderNameLength - 1) + "😀" + "b";

        var folder = MediaStoreNames.SanitizeFolderName(input);

        Assert.Equal(MediaStoreNames.MaxFolderNameLength - 1, folder.Length);
        Assert.Equal(new string('a', MediaStoreNames.MaxFolderNameLength - 1), folder);
    }

    [Fact]
    public void Folder_name_is_truncated_to_the_limit()
    {
        var folder = MediaStoreNames.SanitizeFolderName(new string('a', 500));

        Assert.Equal(MediaStoreNames.MaxFolderNameLength, folder.Length);
    }

    [Fact]
    public void Folder_name_does_not_end_with_a_space_or_dot_after_truncation()
    {
        // 79 znaków, kropka na granicy limitu 80 i dalszy tekst - obcięcie nie może zostawić kropki na końcu.
        var input = new string('a', MediaStoreNames.MaxFolderNameLength - 1) + ". tail";

        var folder = MediaStoreNames.SanitizeFolderName(input);

        Assert.Equal(new string('a', MediaStoreNames.MaxFolderNameLength - 1), folder);
        Assert.DoesNotContain(folder[^1], new[] { ' ', '.', '_' });
    }

    [Fact]
    public void File_name_does_not_end_with_a_dot_before_the_extension_after_truncation()
    {
        // 115 znaków + ". tail": obcięcie bazy do limitu kończy się kropką; kropka musi zniknąć, a ".mp3" zostać.
        var input = new string('a', 115) + ". tail" + ".mp3";

        var fileName = MediaStoreNames.SanitizeFileName(input);

        Assert.Equal(new string('a', 115) + ".mp3", fileName);
        Assert.DoesNotContain("..", fileName);
    }

    [Theory]
    [InlineData("Artist - Song.mp3", "Artist - Song.mp3")]
    [InlineData("Artist - Song.MP3", "Artist - Song.MP3")]
    [InlineData("bad/name?.mp3", "bad_name.mp3")]
    [InlineData("..\\evil.mp3", "evil.mp3")]
    [InlineData("Song.", "Song")]
    [InlineData("Song", "Song")]
    [InlineData(".mp3", "track.mp3")]
    [InlineData("", "track")]
    [InlineData(null, "track")]
    public void File_name_keeps_the_extension_and_drops_invalid_characters(string? input, string expected)
    {
        Assert.Equal(expected, MediaStoreNames.SanitizeFileName(input));
    }

    [Fact]
    public void File_name_with_invalid_extension_loses_the_extension()
    {
        Assert.Equal("Song", MediaStoreNames.SanitizeFileName("Song.m?3"));
    }

    [Fact]
    public void File_name_is_truncated_with_the_extension_counted()
    {
        var name = new string('a', 500) + ".mp3";

        var fileName = MediaStoreNames.SanitizeFileName(name);

        Assert.Equal(MediaStoreNames.MaxFileNameLength, fileName.Length);
        Assert.EndsWith(".mp3", fileName, StringComparison.Ordinal);
    }

    [Fact]
    public void File_name_with_invalid_extension_and_only_special_characters_gets_the_fallback_base()
    {
        Assert.Equal("track", MediaStoreNames.SanitizeFileName("???"));
    }

    [Theory]
    [InlineData("Chill", "Music/MusicSync/Chill/")]
    [InlineData("", "Music/MusicSync/Playlista/")]
    [InlineData("../../etc", "Music/MusicSync/etc/")]
    public void Relative_path_points_to_the_library_and_ends_with_a_slash(string playlist, string expected)
    {
        Assert.Equal(expected, MediaStoreNames.BuildRelativePath(playlist));
    }
}
