using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

/// <summary>使用仓库内真实数据的集成测试（加载一次，约 2–3 秒）。</summary>
public class InputDataIntegrationTests
{
    [Fact]
    public void PinyinData_IsPresentAndLargeEnough()
    {
        Assert.True(PinyinLexicon.Instance.WordCount > 300_000);
        Assert.True(StrokeEngine.Instance.EntryCount > 30_000);
    }

    [Theory]
    [InlineData("nihao")]
    [InlineData("nh")]
    [InlineData("nih")]
    public void Pinyin_ProducesNiHao(string input)
    {
        var engine = new PinyinEngine(PinyinLexicon.Instance);

        var result = engine.Query(input, 8);

        Assert.Contains(result.Candidates, candidate => candidate.Text == "你好");
    }

    [Fact]
    public void Pinyin_Polyphone_ChongQing()
    {
        var engine = new PinyinEngine(PinyinLexicon.Instance);

        var result = engine.Query("chongqing", 10);

        Assert.Equal("重庆", result.Candidates[0].Text);
    }

    [Fact]
    public void Pinyin_Fuzzy_ZhangZhuangStyleInput()
    {
        var engine = new PinyinEngine(PinyinLexicon.Instance, new HandwritingIme.Core.Models.FuzzyPinyinOptions
        {
            ZhZ = true,
            AnAng = true,
        });

        var result = engine.Query("zongguo", 10);

        Assert.Equal("中国", result.Candidates[0].Text);
    }

    [Fact]
    public void Stroke_ProducesNiAndNiHao()
    {
        var engine = StrokeEngine.Instance;

        Assert.Equal("你", engine.Query("3235234", 5).Candidates[0].Text);
        Assert.Equal("你好", engine.Query("3235234531521", 5).Candidates[0].Text);
    }

    [Fact]
    public void Stroke_Wildcard_Works()
    {
        var result = StrokeEngine.Instance.Query("3235*", 20);

        Assert.NotEmpty(result.Candidates);
        Assert.Contains(result.Candidates, candidate => candidate.Text == "你");
    }
}
