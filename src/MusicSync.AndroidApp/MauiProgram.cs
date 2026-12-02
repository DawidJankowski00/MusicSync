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
		builder.Services.AddSingleton<ISyncForegroundService>(_ =>
			new AndroidSyncForegroundService(Android.App.Application.Context));
#endif
		builder.Services.AddSingleton(services => new SyncOrchestrator(
			services.GetRequiredService<ISyncApiClient>(),
			services.GetRequiredService<ITrackLibrary>(),
			services.GetRequiredService<SyncOrchestratorOptions>(),
			foregroundService: services.GetService<ISyncForegroundService>()));
		builder.Services.AddSingleton<MainViewModel>();
		builder.Services.AddSingleton<MainPage>();

#if DEBUG
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}
