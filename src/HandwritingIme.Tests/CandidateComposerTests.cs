using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class CandidateComposerTests
{
    [Fact]
    public void ComposeLines_SingleLine_KeepsOrder()
    {
        var result = CandidateComposer.ComposeLines(new[] { new[] { "你", "泥", "妮" } }, 3);

        Assert.Equal(new[] { "你", "泥", "妮" }, result.Select(c => c.Text));
        Assert.Equal(new[] { 1, 2, 3 }, result.Select(c => c.Rank));
    }

    [Fact]
    public void ComposeLines_TwoLines_CombinesCandidates()
    {
        var result = CandidateComposer.ComposeLines(new[]
        {
            new[] { "你", "泥" },
            new[] { "好", "号" },
        }, 4);

        Assert.Equal(4, result.Count);
        Assert.Equal("你好", result[0].Text);
        Assert.Contains(result, c => c.Text == "你好");
        Assert.Contains(result, c => c.Text == "泥号");
    }

    [Fact]
    public void ComposeLines_RespectsMaxCandidates()
    {
        var result = CandidateComposer.ComposeLines(new[]
        {
            new[] { "一", "二", "三", "四" },
            new[] { "甲", "乙", "丙", "丁" },
        }, 2);

        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void ComposeLines_SkipsEmptyLines()
    {
        var result = CandidateComposer.ComposeLines(new[]
        {
            Array.Empty<string>(),
            new[] { "好" },
            new[] { "" },
        }, 5);

        Assert.Single(result);
        Assert.Equal("好", result[0].Text);
    }

    [Fact]
    public void ComposeLines_EmptyInput_ReturnsEmpty()
    {
        Assert.Empty(CandidateComposer.ComposeLines(Array.Empty<IReadOnlyList<string>>(), 5));
        Assert.Empty(CandidateComposer.ComposeLines(null, 5));
    }

    [Fact]
    public void ComposeLines_BeyondMaxLines_UsesFirstCandidateAsSuffix()
    {
        var result = CandidateComposer.ComposeLines(new[]
        {
            new[] { "一" },
            new[] { "二" },
            new[] { "三" },
            new[] { "四" },
        }, 4, maxLines: 2);

        Assert.NotEmpty(result);
        Assert.All(result, c => Assert.EndsWith("三四", c.Text));
    }
}
