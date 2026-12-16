using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class StrokeEngineTests
{
    private static StrokeEngine CreateEngine() => StrokeEngine.Load(new StringReader(
        "你\t1000\t3235234\n" +
        "好\t900\t531521\n" +
        "你好\t800\t3235234531521\n" +
        "化\t700\t3235\n" +
        "人\t600\t34\n" +
        "入\t500\t34\n"));

    [Fact]
    public void Query_FullCode_ReturnsExactCharacterFirst()
    {
        var result = CreateEngine().Query("3235234");

        Assert.Equal("你", result.Candidates[0].Text);
    }

    [Fact]
    public void Query_PhraseCode_ReturnsPhrase()
    {
        var result = CreateEngine().Query("3235234531521");

        Assert.Equal("你好", result.Candidates[0].Text);
    }

    [Fact]
    public void Query_GroupWordSeparator_JoinsTwoStrokeSegments()
    {
        // 「组词」插入的 ' 只用于界面显示分段，查询时被忽略：你好 = 你(3235234) + 好(531521)。
        var result = CreateEngine().Query("3235234'531521");

        Assert.Equal("3235234531521", result.CodeDisplay);
        Assert.Equal("你好", result.Candidates[0].Text);
    }

    [Fact]
    public void Query_Prefix_ReturnsMultipleCandidates()
    {
        var result = CreateEngine().Query("3235");

        Assert.Contains(result.Candidates, candidate => candidate.Text == "化");
        Assert.Contains(result.Candidates, candidate => candidate.Text == "你");
    }

    [Fact]
    public void Query_Wildcard_MatchesAnyStroke()
    {
        var result = CreateEngine().Query("3*");

        Assert.Contains(result.Candidates, candidate => candidate.Text == "人");
        Assert.Contains(result.Candidates, candidate => candidate.Text == "入");
        Assert.Contains(result.Candidates, candidate => candidate.Text == "你");
    }

    [Fact]
    public void Query_Empty_ReturnsHint()
    {
        var result = CreateEngine().Query("");

        Assert.Empty(result.Candidates);
        Assert.NotEmpty(result.Hint);
    }

    [Fact]
    public void Query_NoMatch_ReturnsHint()
    {
        var result = CreateEngine().Query("5555555");

        Assert.Empty(result.Candidates);
        Assert.NotEmpty(result.Hint);
    }

    [Theory]
    [InlineData("123", "123")]
    [InlineData("1 2,3", "123")]
    [InlineData("1?3*", "1*3*")]
    [InlineData("1234567890", "12345*")]
    public void Normalize_KeepsDigitsAndWildcards(string input, string expected)
    {
        Assert.Equal(expected, StrokeEngine.Normalize(input));
    }

    [Theory]
    [InlineData("323", "3235234", true)]
    [InlineData("3*3", "3235234", true)]
    [InlineData("32352345", "3235234", false)]
    [InlineData("423", "3235234", false)]
    public void MatchesPrefix_RespectsWildcards(string pattern, string code, bool expected)
    {
        Assert.Equal(expected, StrokeEngine.MatchesPrefix(pattern, code));
    }
}
