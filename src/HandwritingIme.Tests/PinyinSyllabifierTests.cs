using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class PinyinSyllabifierTests
{
    private static PinyinSyllabifier CreateSyllabifier()
    {
        var frequencies = new Dictionary<string, long>
        {
            ["ni"] = 50000,
            ["hao"] = 40000,
            ["xian"] = 30000,
            ["xi"] = 5000,
            ["an"] = 5000,
            ["xiang"] = 20000,
            ["zhong"] = 60000,
            ["guo"] = 50000,
            ["chang"] = 20000,
            ["zhang"] = 15000,
            ["a"] = 3000,
        };

        return new PinyinSyllabifier(frequencies);
    }

    [Fact]
    public void Segment_Nihao_SplitsIntoNiHao()
    {
        var result = CreateSyllabifier().Segment("nihao");

        Assert.NotEmpty(result);
        Assert.Equal("ni'hao", result[0].Display);
        Assert.False(result[0].HasPartial);
        Assert.Equal(2, result[0].Segments.Count);
    }

    [Fact]
    public void Segment_Xian_PrefersSingleSyllableButKeepsAlternative()
    {
        var result = CreateSyllabifier().Segment("xian", maxResults: 8);

        Assert.Equal("xian", result[0].Display);
        Assert.Contains(result, item => item.Display == "xi'an");
    }

    [Fact]
    public void Segment_PartialFinal_Nih_ProducesPartialH()
    {
        var result = CreateSyllabifier().Segment("nih");

        var best = result[0];
        Assert.True(best.HasPartial);
        Assert.Equal(2, best.Segments.Count);
        Assert.Equal("ni", best.Segments[0].Text);
        Assert.Equal("h", best.Segments[1].Text);
        Assert.True(best.Segments[1].IsPartial);
    }

    [Fact]
    public void Segment_Apostrophe_ForcesBoundary()
    {
        var result = CreateSyllabifier().Segment("xi'an");

        Assert.NotEmpty(result);
        Assert.Equal("xi'an", result[0].Display);
        Assert.Equal(new[] { "xi", "an" }, result[0].Segments.Select(segment => segment.Text));
    }

    [Fact]
    public void Segment_Empty_ReturnsEmpty()
    {
        var result = CreateSyllabifier().Segment("   ");

        Assert.Empty(result);
    }

    [Theory]
    [InlineData("123")]
    [InlineData("你好")]
    [InlineData("!@#")]
    public void Segment_WithoutLetters_ReturnsEmpty(string input)
    {
        Assert.Empty(CreateSyllabifier().Segment(input));
    }

    [Fact]
    public void Normalize_LowercasesAndDropsUnsupportedCharacters()
    {
        Assert.Equal("nihao", PinyinSyllabifier.Normalize(" Ni Hao "));
        Assert.Equal("xi'an", PinyinSyllabifier.Normalize("XI'AN"));
        Assert.Equal(string.Empty, PinyinSyllabifier.Normalize("123"));
    }
}
