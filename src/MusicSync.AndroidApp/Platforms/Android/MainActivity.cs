using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.View;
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
        ApplyDarkSystemBars();
        Services.NotificationPermissionHelper.RequestIfNeeded(this);
        HandleShareIntent(Intent);
    }

    protected override void OnPostResume()
    {
        base.OnPostResume();
        ApplyDarkSystemBars();
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus)
        {
            ApplyDarkSystemBars();
        }
    }

    private void ApplyDarkSystemBars()
    {
        if (Window is not { } window)
        {
            return;
        }

        var topColor = Android.Graphics.Color.ParseColor("#0D0D0D");
        var bottomColor = Android.Graphics.Color.ParseColor("#121212");

        // Czarny pasek stanu i dolny pasek nawigacji z jasnymi ikonami, niezależnie od motywu systemu.
        window.DecorView.SetBackgroundColor(topColor);
        if (OperatingSystem.IsAndroidVersionAtLeast(23))
        {
#pragma warning disable CA1422 // Zapewnia ciemne paski również na telefonach i emulatorze bez względu na colors.xml.
            window.SetStatusBarColor(topColor);
            window.SetNavigationBarColor(bottomColor);
#pragma warning restore CA1422
        }

        var controller = WindowCompat.GetInsetsController(window, window.DecorView);
        if (controller is not null)
        {
            controller.AppearanceLightStatusBars = false;
            controller.AppearanceLightNavigationBars = false;
        }

        // MAUI Shell tworzy DrawerLayout dopiero po zbudowaniu strony; ustawiamy też jego tło paska stanu.
        ApplyDrawerStatusBarColor(window.DecorView, topColor, bottomColor);
        window.DecorView.Post(() => ApplyDrawerStatusBarColor(window.DecorView, topColor, bottomColor));
        window.DecorView.PostDelayed(() => ApplyDrawerStatusBarColor(window.DecorView, topColor, bottomColor), 150);
    }

    private static void ApplyDrawerStatusBarColor(
        Android.Views.View root,
        Android.Graphics.Color topColor,
        Android.Graphics.Color bottomColor)
    {
        root.FindViewById(Android.Resource.Id.StatusBarBackground)?.SetBackgroundColor(topColor);
        root.FindViewById(Android.Resource.Id.NavigationBarBackground)?.SetBackgroundColor(bottomColor);

        if (root is AndroidX.DrawerLayout.Widget.DrawerLayout drawer)
        {
            drawer.SetStatusBarBackgroundColor(topColor);
        }

        if (root.Background is Android.Graphics.Drawables.ColorDrawable colorDrawable &&
            (colorDrawable.Color == Android.Graphics.Color.ParseColor("#512BD4") ||
             colorDrawable.Color == Android.Graphics.Color.ParseColor("#2B0B98")))
        {
            root.SetBackgroundColor(topColor);
        }

        if (root is Android.Views.ViewGroup group)
        {
            for (var i = 0; i < group.ChildCount; i++)
            {
                if (group.GetChildAt(i) is { } child)
                {
                    ApplyDrawerStatusBarColor(child, topColor, bottomColor);
                }
            }
        }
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
