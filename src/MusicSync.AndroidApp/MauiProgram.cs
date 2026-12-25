using Microsoft.Extensions.Logging;
using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.ViewModels;
using MusicSync.AndroidApp.Views;
using ZXing.Net.Maui.Controls;

namespace MusicSync.AndroidApp;

public static class MauiProgram
{
	/// <summary>Player state changes arrive on various threads; views are updated on the UI thread.</summary>
	private static void RunOnMainThread(Action action)
	{
		if (MainThread.IsMainThread)
		{
			action();
		}
		else
		{
			MainThread.BeginInvokeOnMainThread(action);
		}
	}

	public static MauiApp CreateMauiApp()
	{
		// Texts in Polish on a Polish system, in English everywhere else (MS-69).
		AppCulture.Apply(System.Globalization.CultureInfo.CurrentUICulture);

		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.UseBarcodeReader()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
			});

		// Main screen: one orchestrator per process (the job list and the polling loop outlive the page).
		// The timeout covers waiting for the response headers; file downloads stream the body
		// (ResponseHeadersRead), so large files are not cut off by it.
		builder.Services.AddSingleton<ISyncApiClient>(_ =>
			new SyncApiClient(new HttpClient { Timeout = TimeSpan.FromMinutes(2) }));
		builder.Services.AddSingleton<ISettingsStore, MauiSettingsStore>();
		builder.Services.AddSingleton<IShareLinkInbox>(ShareLinkInbox.Current);
		builder.Services.AddSingleton<IMainPlatform, MauiMainPlatform>();
		builder.Services.AddSingleton(new SyncOrchestratorOptions
		{
			TempDirectory = Path.Combine(FileSystem.CacheDirectory, "downloads"),
		});
#if ANDROID
		builder.Services.AddSingleton<ITrackLibrary>(_ =>
			new MediaStoreTrackLibrary(Android.App.Application.Context.ContentResolver!));
		// One ForegroundService notification for jobs and playlist updates: it goes away when both are done.
		builder.Services.AddSingleton(_ =>
			new SharedSyncForegroundService(new AndroidSyncForegroundService(Android.App.Application.Context)));

		// Live playlists: library index in the app data, tracks in Music/MusicSync/All, playlists as .m3u8.
		builder.Services.AddSingleton<ILibraryIndexStore>(_ =>
			new JsonLibraryIndexStore(Path.Combine(FileSystem.AppDataDirectory, "library-index.json")));
		builder.Services.AddSingleton(services => new PlaylistUpdateService(
			services.GetRequiredService<ISyncApiClient>(),
			services.GetRequiredService<ILibraryIndexStore>(),
			new MediaStorePlaylistTrackLibrary(Android.App.Application.Context.ContentResolver!),
			new MediaStorePlaylistFileStore(Android.App.Application.Context.ContentResolver!),
			new PlaylistUpdateOptions { TempDirectory = Path.Combine(FileSystem.CacheDirectory, "playlist-update") },
			foregroundService: services.GetRequiredService<SharedSyncForegroundService>().Playlists,
			// At startup old Music/MusicSync/<playlist> folders move to All (MS-30) through the update queue,
			// because the migration and the update write the same index.
			legacyMigration: new MusicSync.AndroidApp.Media.AndroidLibraryMigrationMediaStore(
				Android.App.Application.Context.ContentResolver!),
			// An update stopped by Android continues its job on the PC at the next run, also after an app restart.
			jobStore: new PlaylistJobStore(Path.Combine(FileSystem.AppDataDirectory, "playlist-jobs.json"))));

		// Player (MS-42): one ExoPlayer per process, queue and history in the app data, files from MediaStore.
		builder.Services.AddSingleton<MusicSync.AndroidApp.Services.Player.IPlaybackHistoryStore>(_ =>
			new MusicSync.AndroidApp.Services.Player.JsonPlaybackHistoryStore(
				Path.Combine(FileSystem.AppDataDirectory, "playback-history.json")));
		builder.Services.AddSingleton<MusicSync.AndroidApp.Services.Player.IPlaybackQueueStore>(_ =>
			new MusicSync.AndroidApp.Services.Player.JsonPlaybackQueueStore(
				Path.Combine(FileSystem.AppDataDirectory, "playback-queue.json")));
		builder.Services.AddSingleton<MusicSync.AndroidApp.Services.Player.ICoverArtSource>(_ =>
			new MusicSync.AndroidApp.Playback.AndroidCoverArtSource(Android.App.Application.Context));
		builder.Services.AddSingleton(services => new MusicSync.AndroidApp.Playback.AndroidPlaybackController(
			Android.App.Application.Context,
			services.GetRequiredService<MusicSync.AndroidApp.Services.Player.IPlaybackQueueStore>(),
			services.GetRequiredService<MusicSync.AndroidApp.Services.Player.IPlaybackHistoryStore>(),
			cancellationToken => MusicSync.AndroidApp.Services.Player.PlayerLibraryBuilder.LoadAsync(
				services.GetRequiredService<ILibraryIndexStore>(),
				MusicSync.AndroidApp.Playback.MediaStoreTrackFileResolver.Load(Android.App.Application.Context.ContentResolver!),
				cancellationToken)));
		builder.Services.AddSingleton<MusicSync.AndroidApp.Services.Player.IPlaybackController>(services =>
			services.GetRequiredService<MusicSync.AndroidApp.Playback.AndroidPlaybackController>());
		builder.Services.AddSingleton<MusicSync.AndroidApp.Services.Player.IAudioOutputPlatform>(services =>
			new MusicSync.AndroidApp.AudioOutput.AndroidAudioOutputPlatform(
				Android.App.Application.Context,
				services.GetRequiredService<MusicSync.AndroidApp.Playback.AndroidPlaybackController>()));
		builder.Services.AddSingleton<MusicSync.AndroidApp.Services.Player.IAudioOutputController>(services =>
			new MusicSync.AndroidApp.Services.Player.AudioOutputController(
				services.GetRequiredService<MusicSync.AndroidApp.Services.Player.IAudioOutputPlatform>()));
		builder.Services.AddTransient<IMauiInitializeService, MusicSync.AndroidApp.Playback.PlaybackRestoreInitializer>();

		// Player screens (MS-43): the library is read on demand so the tab sees the result of playlist updates.
		builder.Services.AddSingleton<MusicSync.AndroidApp.Services.Player.IPlayerLibraryProvider>(services =>
			new MusicSync.AndroidApp.Services.Player.DelegatePlayerLibraryProvider(cancellationToken =>
				MusicSync.AndroidApp.Services.Player.PlayerLibraryBuilder.LoadAsync(
					services.GetRequiredService<ILibraryIndexStore>(),
					MusicSync.AndroidApp.Playback.MediaStoreTrackFileResolver.Load(Android.App.Application.Context.ContentResolver!),
					cancellationToken)));
		builder.Services.AddSingleton(services => new MusicSync.AndroidApp.ViewModels.PlayerCovers(
			services.GetRequiredService<MusicSync.AndroidApp.Services.Player.ICoverArtSource>()));
		builder.Services.AddSingleton<MusicSync.AndroidApp.ViewModels.IPlayerNavigator, MusicSync.AndroidApp.Views.ShellPlayerNavigator>();
		builder.Services.AddSingleton(services => new MusicSync.AndroidApp.ViewModels.MiniPlayerViewModel(
			services.GetRequiredService<MusicSync.AndroidApp.Services.Player.IPlaybackController>(),
			services.GetRequiredService<MusicSync.AndroidApp.ViewModels.IPlayerNavigator>(),
			services.GetRequiredService<MusicSync.AndroidApp.ViewModels.PlayerCovers>(),
			RunOnMainThread,
			services.GetRequiredService<MusicSync.AndroidApp.Services.Player.IAudioOutputController>()));
		builder.Services.AddSingleton(services => new MusicSync.AndroidApp.ViewModels.PlayerHomeViewModel(
			services.GetRequiredService<MusicSync.AndroidApp.Services.Player.IPlayerLibraryProvider>(),
			services.GetRequiredService<MusicSync.AndroidApp.Services.Player.IPlaybackController>(),
			services.GetRequiredService<MusicSync.AndroidApp.Services.Player.IPlaybackHistoryStore>(),
			services.GetRequiredService<MusicSync.AndroidApp.ViewModels.IPlayerNavigator>(),
			services.GetRequiredService<MusicSync.AndroidApp.ViewModels.PlayerCovers>(),
			dispatch: RunOnMainThread));
		builder.Services.AddTransient(services => new MusicSync.AndroidApp.ViewModels.SearchViewModel(
			services.GetRequiredService<MusicSync.AndroidApp.Services.Player.IPlayerLibraryProvider>(),
			services.GetRequiredService<MusicSync.AndroidApp.Services.Player.IPlaybackController>(),
			services.GetRequiredService<MusicSync.AndroidApp.ViewModels.IPlayerNavigator>(),
			services.GetRequiredService<MusicSync.AndroidApp.ViewModels.PlayerCovers>(),
			RunOnMainThread));
		builder.Services.AddTransient(services => new MusicSync.AndroidApp.ViewModels.PlaylistDetailViewModel(
			services.GetRequiredService<MusicSync.AndroidApp.Services.Player.IPlayerLibraryProvider>(),
			services.GetRequiredService<MusicSync.AndroidApp.Services.Player.IPlaybackController>(),
			services.GetRequiredService<MusicSync.AndroidApp.ViewModels.PlayerCovers>(),
			RunOnMainThread));
		builder.Services.AddTransient(services => new MusicSync.AndroidApp.ViewModels.NowPlayingViewModel(
			services.GetRequiredService<MusicSync.AndroidApp.Services.Player.IPlaybackController>(),
			services.GetRequiredService<MusicSync.AndroidApp.ViewModels.PlayerCovers>(),
			services.GetRequiredService<MusicSync.AndroidApp.Services.Player.IPlayerLibraryProvider>(),
			RunOnMainThread,
			services.GetRequiredService<MusicSync.AndroidApp.Services.Player.IAudioOutputController>()));
		builder.Services.AddTransient(services => new MusicSync.AndroidApp.ViewModels.QueueViewModel(
			services.GetRequiredService<MusicSync.AndroidApp.Services.Player.IPlaybackController>(),
			services.GetRequiredService<MusicSync.AndroidApp.ViewModels.PlayerCovers>(),
			RunOnMainThread));
		// Pages are transient: a page belongs to one window, and leaving the app with Back destroys the window
		// and its services (MS-87). State that must survive lives in the singleton view models.
		builder.Services.AddTransient<MusicSync.AndroidApp.Views.PlayerPage>();
		builder.Services.AddTransient<MusicSync.AndroidApp.Views.SearchPage>();
		builder.Services.AddTransient<MusicSync.AndroidApp.Views.PlaylistDetailPage>();
		builder.Services.AddTransient<MusicSync.AndroidApp.Views.NowPlayingPage>();
		builder.Services.AddTransient<MusicSync.AndroidApp.Views.QueuePage>();
		MusicSync.AndroidApp.Views.ShellPlayerNavigator.RegisterRoutes();
#endif
		builder.Services.AddSingleton(services =>
		{
			var orchestrator = new SyncOrchestrator(
				services.GetRequiredService<ISyncApiClient>(),
				services.GetRequiredService<ITrackLibrary>(),
				services.GetRequiredService<SyncOrchestratorOptions>(),
				foregroundService: services.GetService<SharedSyncForegroundService>()?.Jobs);
			// A finished album or track goes into the library at once, not at the next app start.
			orchestrator.FilesSaved += async (_, folder) =>
			{
				try
				{
					if (services.GetService<PlaylistUpdateService>() is { } updates)
					{
						await updates.ImportJobFolderAsync(folder);
					}
				}
				catch (Exception ex)
				{
					// The next app start moves the files anyway.
					System.Diagnostics.Debug.WriteLine($"Job import: {ex.Message}");
				}
			};
			return orchestrator;
		});
		builder.Services.AddSingleton<MainViewModel>();
		builder.Services.AddTransient<MainPage>();

#if DEBUG
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}
