namespace MusicSync.AndroidApp.Tests;

/// <summary>
/// Manifest nie może żądać szerokiego dostępu do pamięci - zapis idzie przez MediaStore (Android 10+).
/// </summary>
public sealed class AndroidManifestTests
{
    private static readonly string ManifestPath =
        Path.Combine(AppContext.BaseDirectory, "AndroidManifest.xml");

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
        var manifest = File.ReadAllText(ManifestPath);

        Assert.DoesNotContain(permission, manifest, StringComparison.Ordinal);
    }
}
