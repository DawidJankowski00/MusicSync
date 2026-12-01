using System.Security.Cryptography;
using System.Text;
using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Tests.Tools;

public sealed class ToolChecksumVerifierTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "musicsync-checksum-tests-" + Guid.NewGuid().ToString("N"));

    public ToolChecksumVerifierTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void ParseExpectedSha256_parses_standard_and_binary_formats_and_ignores_similar_names()
    {
        var sigHash = new string('1', 64);
        var targetHash = "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789";
        var content = $"""
            # SHA256SUMS
            {sigHash}  yt-dlp.exe.sig
            {targetHash} *./yt-dlp.exe
            """;

        var parsed = ToolChecksumVerifier.ParseExpectedSha256(content, "yt-dlp.exe");

        Assert.Equal(targetHash.ToLowerInvariant(), parsed);
    }

    [Fact]
    public void ParseExpectedSha256_throws_when_asset_entry_is_missing()
    {
        var otherHash = new string('a', 64);
        var content = $"{otherHash}  other-file.exe\n";

        Assert.Throws<InvalidDataException>(() =>
            ToolChecksumVerifier.ParseExpectedSha256(content, "yt-dlp.exe"));
    }

    [Fact]
    public async Task VerifyFileAsync_passes_for_matching_hash_and_throws_on_mismatch()
    {
        var filePath = Path.Combine(_tempDir, "sample.bin");
        var payload = Encoding.UTF8.GetBytes("verified-binary-content");
        await File.WriteAllBytesAsync(filePath, payload);

        var expectedHash = Convert.ToHexStringLower(SHA256.HashData(payload));
        await ToolChecksumVerifier.VerifyFileAsync(filePath, expectedHash, "sample.bin");

        var wrongHash = new string(expectedHash[0] == '0' ? '1' : '0', 64);
        var ex = await Assert.ThrowsAsync<ToolChecksumMismatchException>(() =>
            ToolChecksumVerifier.VerifyFileAsync(filePath, wrongHash, "sample.bin"));

        Assert.Equal("sample.bin", ex.AssetName);
        Assert.Equal(wrongHash, ex.ExpectedSha256);
        Assert.Equal(expectedHash, ex.ActualSha256);
    }
}
