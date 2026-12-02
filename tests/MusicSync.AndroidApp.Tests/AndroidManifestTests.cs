namespace MusicSync.AndroidApp.Tests;

/// <summary>
/// Manifest Androida musi pozwalać na czysty HTTP do serwera PC w sieci LAN lub przez Tailscale
/// (MVP nie ma TLS) i musi mieć uprawnienie INTERNET. Bez tego „Testuj połączenie” i późniejsza
/// synchronizacja nie dojdą do serwera, choć adres i klucz są poprawne.
/// </summary>
public class AndroidManifestTests
{
    private static string ReadManifest() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "AndroidManifest.xml"));

    [Fact]
    public void Allows_cleartext_http_to_the_local_pc_server()
    {
        Assert.Contains("android:usesCleartextTraffic=\"true\"", ReadManifest());
    }

    [Fact]
    public void Has_internet_permission()
    {
        Assert.Contains("android.permission.INTERNET", ReadManifest());
    }
}
