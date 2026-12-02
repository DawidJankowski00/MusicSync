namespace MusicSync.AndroidApp.Tests;

/// <summary>
/// Manifest Androida: zapis idzie przez MediaStore (bez szerokiego dostępu do pamięci), a aplikacja
/// musi łączyć się z własnym serwerem PC po czystym HTTP w sieci LAN lub przez Tailscale (MVP bez TLS).
/// Bez <c>usesCleartextTraffic</c> „Testuj połączenie” i późniejsza synchronizacja nie dojdą do serwera,
/// choć adres i klucz są poprawne.
/// </summary>
public sealed class AndroidManifestTests
{
    private static readonly string ManifestPath =
        Path.Combine(AppContext.BaseDirectory, "AndroidManifest.xml");

    private static string ReadManifest() => File.ReadAllText(ManifestPath);

    [Fact]
    public void Manifest_exists_next_to_the_test_binary()
    {
        Assert.True(File.Exists(ManifestPath), $"Brak {ManifestPath} - sprawdź CopyToOutputDirectory w csproj testów.");
    }

    [Theory]
    [InlineData("android.permission.MANAGE_EXTERNAL_STORAGE")]
    [InlineData("android.permission.WRITE_EXTERNAL_STORAGE")]
    [InlineData("android.permission.READ_EXTERNAL_STORAGE")]
    public void Manifest_does_not_request_broad_storage_permissions(string permission)
    {
        Assert.DoesNotContain(permission, ReadManifest(), StringComparison.Ordinal);
    }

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

    [Fact]
    public void Has_foreground_service_data_sync_and_notification_permissions()
    {
        var manifest = ReadManifest();
        Assert.Contains("android.permission.FOREGROUND_SERVICE", manifest);
        Assert.Contains("android.permission.FOREGROUND_SERVICE_DATA_SYNC", manifest);
        Assert.Contains("android.permission.POST_NOTIFICATIONS", manifest);
    }

    [Fact]
    public void Does_not_back_up_the_secure_storage_key()
    {
        // Klucz w SecureStorage jest zaszyfrowany keystore'em urządzenia; kopia na innym telefonie
        // i tak by go nie odszyfrowała, więc Auto Backup jest wyłączony (użytkownik wpisze klucz ponownie).
        Assert.Contains("android:allowBackup=\"false\"", ReadManifest());
    }
}
