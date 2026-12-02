using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Microsoft.Extensions.DependencyInjection;
using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
[IntentFilter([Intent.ActionSend], Categories = [Intent.CategoryDefault], DataMimeType = "text/plain")]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Services.NotificationPermissionHelper.RequestIfNeeded(this);
        HandleShareIntent(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Intent = intent;
        HandleShareIntent(intent);
    }

    private static void HandleShareIntent(Intent? intent)
    {
        if (intent is null || !string.Equals(intent.Action, Intent.ActionSend, StringComparison.Ordinal))
        {
            return;
        }

        if (intent.Type is not null && !intent.Type.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var sharedText = intent.GetStringExtra(Intent.ExtraText);
        var inbox = IPlatformApplication.Current?.Services?.GetService<IShareLinkInbox>()
                    ?? ShareLinkInbox.Current;

        if (inbox.TryPublishSharedText(sharedText))
        {
            // Usuwa obsłużony dodatek, aby obrót ekranu nie powtarzał tego samego linku.
            intent.RemoveExtra(Intent.ExtraText);
        }
    }
}
