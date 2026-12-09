using MusicSync.PcServer.Configuration;

namespace MusicSync.PcServer.Tests.Configuration;

public sealed class ApiKeyGeneratorTests
{
    private static readonly char[] ConfusingCharacters = ['0', 'O', 'o', '1', 'l', 'I', 'i'];

    [Fact]
    public void Generate_returns_24_unambiguous_characters_excluding_confusing_glyphs()
    {
        for (var i = 0; i < 64; i++)
        {
            var key = ApiKeyGenerator.Generate();

            Assert.Equal(24, key.Length);
            Assert.DoesNotContain(key, ch => ConfusingCharacters.Contains(ch));
            Assert.All(key, ch => Assert.Contains(ch, ApiKeyGenerator.Alphabet));
        }
    }

    [Fact]
    public void Generate_returns_distinct_values_across_calls()
    {
        var keys = Enumerable.Range(0, 32).Select(_ => ApiKeyGenerator.Generate()).ToList();

        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Generate_rejects_non_positive_length(int length)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ApiKeyGenerator.Generate(length));
    }
}
