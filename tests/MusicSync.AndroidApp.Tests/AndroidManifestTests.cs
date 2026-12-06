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
    public void Manifest_does_not_request_broad_storage_permissions(string permission)
    {
        Assert.DoesNotContain(permission, ReadManifest(), StringComparison.Ordinal);
    }

    [Fact]
    public void Reads_other_owners_audio_files_with_read_media_audio_and_legacy_read_only_up_to_api_32()
    {
        // MS-51: po ponownej instalacji pliki w Music/MusicSync/All należą do poprzedniej instalacji;
        // odtwarzacz widzi je tylko ze zgodą na odczyt audio. Stare READ_EXTERNAL_STORAGE tylko do Androida 12.
        var permissions = System.Xml.Linq.XDocument.Load(ManifestPath).Root!
            .Elements("uses-permission")
            .ToDictionary(
                e => e.Attribute(AndroidName("name"))!.Value,
                e => e.Attribute(AndroidName("maxSdkVersion"))?.Value);

        Assert.True(permissions.TryGetValue("android.permission.READ_MEDIA_AUDIO", out var mediaMax));
        Assert.Null(mediaMax);
        Assert.True(permissions.TryGetValue("android.permission.READ_EXTERNAL_STORAGE", out var legacyMax));
        Assert.Equal("32", legacyMax);
    }

    private static System.Xml.Linq.XName AndroidName(string name) =>
        System.Xml.Linq.XNamespace.Get("http://schemas.android.com/apk/res/android") + name;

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
    public void Can_open_the_system_installer_for_an_app_update_but_not_install_silently()
    {
        // MS-38: REQUEST_INSTALL_PACKAGES tylko otwiera instalator systemu, który pyta użytkownika.
        // INSTALL_PACKAGES (cicha instalacja) jest uprawnieniem systemowym i nie może się tu pojawić.
        var manifest = ReadManifest();
        Assert.Contains("\"android.permission.REQUEST_INSTALL_PACKAGES\"", manifest, StringComparison.Ordinal);
        Assert.DoesNotContain("\"android.permission.INSTALL_PACKAGES\"", manifest, StringComparison.Ordinal);
    }

    [Fact]
    public void Update_file_provider_shares_only_the_app_update_cache_folder()
    {
        // Instalator dostaje URI tylko do podkatalogu cache/app-updates, nie do całej pamięci aplikacji.
        var paths = System.Xml.Linq.XDocument.Load(Path.Combine(AppContext.BaseDirectory, "app_update_paths.xml")).Root!;
        var entry = Assert.Single(paths.Elements());
        Assert.Equal("cache-path", entry.Name.LocalName);
        Assert.Equal("app-updates/", entry.Attribute("path")?.Value);
    }

    [Fact]
    public void Does_not_back_up_the_secure_storage_key()
    {
        // Klucz w SecureStorage jest zaszyfrowany keystore'em urządzenia; kopia na innym telefonie
        // i tak by go nie odszyfrowała, więc Auto Backup jest wyłączony (użytkownik wpisze klucz ponownie).
        Assert.Contains("android:allowBackup=\"false\"", ReadManifest());
    }
}
