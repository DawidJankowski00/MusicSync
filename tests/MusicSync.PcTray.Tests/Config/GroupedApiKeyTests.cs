using MusicSync.PcServer.Configuration;
using MusicSync.PcTray.ViewModels;

namespace MusicSync.PcTray.Tests.Config;

public sealed class GroupedApiKeyTests
{
    [Fact]
    public void Generate_returns_six_groups_of_four_unambiguous_characters()
    {
        var key = GroupedApiKey.Generate();

        var groups = key.Split('-');
        Assert.Equal(GroupedApiKey.GroupCount, groups.Length);
        Assert.All(groups, group =>
        {
            Assert.Equal(GroupedApiKey.GroupSize, group.Length);
            Assert.All(group, ch => Assert.Contains(ch, ApiKeyGenerator.Alphabet));
        });
        Assert.Null(GroupedApiKey.Validate(key));
    }

    [Fact]
    public void Generate_produces_distinct_keys()
    {
        var first = GroupedApiKey.Generate();
        var second = GroupedApiKey.Generate();

        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ABCD EFGH")]
    [InlineData("ABCD\tEFGH")]
    [InlineData("ABCD\nEFGH")]
    public void Validate_rejects_empty_and_whitespace_containing_keys(string? candidate)
    {
        Assert.NotNull(GroupedApiKey.Validate(candidate));
    }

    [Theory]
    [InlineData("ABCD-EFGH-JKLM-NPQR-STUV-WXYZ")]
    [InlineData("TRAYTESTKEY2345678ABCDEF")]
    public void Validate_accepts_grouped_and_plain_keys(string candidate)
    {
        Assert.Null(GroupedApiKey.Validate(candidate));
    }
}
