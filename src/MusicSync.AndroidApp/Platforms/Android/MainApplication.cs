using Android.App;
using Android.Runtime;
using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp;

[Application]
public class MainApplication : MauiApplication
{
	public MainApplication(IntPtr handle, JniHandleOwnership ownership)
		: base(handle, ownership)
	{
	}

	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

	public override void OnCreate()
	{
		base.OnCreate();
		try
		{
			// Automatyczna aktualizacja playlist (MS-29): przy każdym starcie upewniamy się, że zadanie WorkManager
			// jest zaplanowane albo odwołane zgodnie z włącznikiem w Ustawieniach (domyślnie włączone — Q5).
			var enabled = new PreferencesPlaylistScheduleStore().Load().AutoUpdateEnabled;
			new WorkManagerPlaylistScheduler(this).Apply(enabled);
		}
		catch (Exception ex)
		{
			// Brak harmonogramu nie może zablokować startu aplikacji; przycisk „Aktualizuj playlisty” działa dalej.
			System.Diagnostics.Debug.WriteLine($"Playlist auto-update schedule: {ex.Message}");
		}
	}
}
