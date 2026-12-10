using System.Text.RegularExpressions;

namespace MusicSync.AndroidApp.Tests.Localization;

/// <summary>
/// Files already moved to Resources/Strings keep no Polish user text in code or XAML: a new message added
/// there as a literal would show Polish to English users. Later tasks add their files to the list.
/// </summary>
public sealed partial class NoHardcodedTextTests
{
    public static TheoryData<string> TranslatedFiles() =>
    [
        "AppShell.xaml",
        "Views/SettingsPage.xaml",
        "Views/SettingsPage.xaml.cs",
        "Views/QrScanPage.xaml",
        "Views/QrScanPage.xaml.cs",
        "ViewModels/SettingsViewModel.cs",
        "ViewModels/SettingsUrlValidator.cs",
        "Services/PairingCodeParser.cs",
        "Services/ServerDiscovery.cs",
        "Services/AppUpdateDownload.cs",
        "Services/AppUpdateReleases.cs",
        "Services/AppUpdateService.cs",
        "Services/AppUpdateSettingsViewModel.cs",
        "Services/AppUpdateVersion.cs",
        "Platforms/Android/AppUpdateAndroid.cs",
        "Views/MainPage.xaml",
        "Views/MainPage.xaml.cs",
        "ViewModels/MainViewModel.cs",
        "ViewModels/MainPlaylistItem.cs",
        "Services/SyncOrchestrator.cs",
        "Services/PlaylistUpdateService.cs",
        "Services/PlaylistSchedule.cs",
        "Services/LibraryMigrationPlan.cs",
        "Platforms/Android/PlaylistUpdateWorker.cs",
        "Platforms/Android/LibraryMigration.cs",
        "Platforms/Android/SyncForegroundService.cs",
        "Platforms/Android/MediaStoreSaver.cs",
        "Platforms/Android/MediaStorePlaylistWriter.cs",
        "Views/PlayerPage.xaml",
        "Views/PlayerPage.xaml.cs",
        "Views/PlaylistDetailPage.xaml",
        "Views/PlaylistDetailPage.xaml.cs",
        "Views/NowPlayingPage.xaml",
        "Views/NowPlayingPage.xaml.cs",
        "Views/QueuePage.xaml",
        "Views/QueuePage.xaml.cs",
        "Views/SearchPage.xaml",
        "Views/SearchPage.xaml.cs",
        "Views/AudioOutputSheet.xaml",
        "Views/AudioOutputSheet.xaml.cs",
        "Views/MiniPlayerView.xaml",
        "Views/MiniPlayerView.xaml.cs",
        "ViewModels/PlayerCommon.cs",
        "ViewModels/MiniPlayerViewModel.cs",
        "ViewModels/NowPlayingViewModel.cs",
        "ViewModels/PlayerHomeViewModel.cs",
        "ViewModels/PlaylistDetailViewModel.cs",
        "ViewModels/QueueViewModel.cs",
        "ViewModels/SearchViewModel.cs",
        "Services/Player/AudioOutputModels.cs",
        "Services/Player/AudioOutputController.cs",
        "Services/Player/BrowseTree.cs",
        "Services/Player/PlayerLibrary.cs",
        "Services/Player/PlaybackHistory.cs",
        "Services/Player/PlaybackQueue.cs",
        "Services/Player/PlaybackQueueStore.cs",
        "Services/Player/PlayerLibraryProvider.cs",
        "Services/Player/ICoverArtSource.cs",
        "Services/Player/IPlaybackController.cs",
        "Platforms/Android/Playback/MediaPermissionPrompt.cs",
        "Platforms/Android/Playback/MediaPermissionAndroid.cs",
        "Platforms/Android/Playback/PlaybackService.cs",
        "Platforms/Android/Playback/AndroidCoverArtSource.cs",
        "Platforms/Android/Playback/MediaStoreTrackFileResolver.cs",
        "Platforms/Android/Playback/PlaybackRestoreInitializer.cs",
        "Platforms/Android/Playback/AndroidPlaybackController.cs",
        "Platforms/Android/Auto/AutoArtwork.cs",
        "Platforms/Android/Auto/Media3Jni.cs",
        "Platforms/Android/Auto/AutoLibraryCallback.cs",
        "Platforms/Android/AudioOutput/AndroidAudioOutputPlatform.cs",
    ];

    [Theory]
    [MemberData(nameof(TranslatedFiles))]
    public void Translated_file_has_no_polish_text_outside_comments(string relativePath)
    {
        var path = Path.Combine(AppSourceRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));
        var code = StripComments(File.ReadAllText(path), relativePath.EndsWith(".xaml", StringComparison.Ordinal));

        var offenders = code
            .Split('\n')
            .Select((line, index) => (line, number: index + 1))
            .Where(l => PolishLetter().IsMatch(l.line))
            .Select(l => $"{relativePath}:{l.number}: {l.line.Trim()}")
            .ToArray();

        Assert.Empty(offenders);
    }

    private static string StripComments(string text, bool xaml)
    {
        if (xaml)
        {
            return XmlComment().Replace(text, match => new string('\n', match.Value.Count(c => c == '\n')));
        }

        // Block comments keep their line breaks so line numbers stay right; line comments end at the line break.
        text = BlockComment().Replace(text, match => new string('\n', match.Value.Count(c => c == '\n')));
        return LineComment().Replace(text, string.Empty);
    }

    private static string AppSourceRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "src", "MusicSync.AndroidApp");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("src/MusicSync.AndroidApp not found above the test output folder.");
    }

    [GeneratedRegex("[ąćęłńóśźżĄĆĘŁŃÓŚŹŻ]", RegexOptions.CultureInvariant)]
    private static partial Regex PolishLetter();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex XmlComment();

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex BlockComment();

    [GeneratedRegex(@"//[^\n]*", RegexOptions.CultureInvariant)]
    private static partial Regex LineComment();
}
