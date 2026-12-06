using Microsoft.Extensions.Logging;
using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.ViewModels;
using MusicSync.AndroidApp.Views;

namespace MusicSync.AndroidApp;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
			});

		// Ekran główny: jeden orkiestrator na proces (lista zadań i pętla odpytywania przeżywają stronę).
		// Limit czasu obejmuje czekanie na nagłówki odpowiedzi; pobieranie pliku czyta treść strumieniem
		// (ResponseHeadersRead), więc duże pliki nie są przez niego ucinane.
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
		// Jedno powiadomienie ForegroundService dla zadań i aktualizacji playlist: znika, gdy obie prace się skończą.
		builder.Services.AddSingleton(_ =>
			new SharedSyncForegroundService(new AndroidSyncForegroundService(Android.App.Application.Context)));

		// Żywe playlisty: indeks biblioteki w danych aplikacji, utwory w Music/MusicSync/All, playlisty jako .m3u8.
		builder.Services.AddSingleton<ILibraryIndexStore>(_ =>
			new JsonLibraryIndexStore(Path.Combine(FileSystem.AppDataDirectory, "library-index.json")));
		builder.Services.AddSingleton(services => new PlaylistUpdateService(
			services.GetRequiredService<ISyncApiClient>(),
			services.GetRequiredService<ILibraryIndexStore>(),
			new MediaStorePlaylistTrackLibrary(Android.App.Application.Context.ContentResolver!),
			new MediaStorePlaylistFileStore(Android.App.Application.Context.ContentResolver!),
			new PlaylistUpdateOptions { TempDirectory = Path.Combine(FileSystem.CacheDirectory, "playlist-update") },
			foregroundService: services.GetRequiredService<SharedSyncForegroundService>().Playlists,
			// Przy starcie stare foldery Music/MusicSync/<playlista> idą do All (MS-30) — przez kolejkę aktualizacji,
			// bo migracja i aktualizacja zapisują ten sam indeks.
			legacyMigration: new MusicSync.AndroidApp.Media.AndroidLibraryMigrationMediaStore(
				Android.App.Application.Context.ContentResolver!)));

		// Odtwarzacz (MS-42): jeden ExoPlayer na proces, kolejka i historia w danych aplikacji, pliki z MediaStore.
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
		builder.Services.AddTransient<IMauiInitializeService, MusicSync.AndroidApp.Playback.PlaybackRestoreInitializer>();
#endif
		builder.Services.AddSingleton(services => new SyncOrchestrator(
			services.GetRequiredService<ISyncApiClient>(),
			services.GetRequiredService<ITrackLibrary>(),
			services.GetRequiredService<SyncOrchestratorOptions>(),
			foregroundService: services.GetService<SharedSyncForegroundService>()?.Jobs));
		builder.Services.AddSingleton<MainViewModel>();
		builder.Services.AddSingleton<MainPage>();

#if DEBUG
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}
