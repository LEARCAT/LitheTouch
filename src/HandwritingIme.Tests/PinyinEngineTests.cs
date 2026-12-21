using System.Text;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class PinyinEngineTests
{
    private static PinyinLexicon CreateLexicon(params string[] extraEntries)
    {
        var entries = new List<string>
        {
            "你好\t725\tni hao",
            "你好吗\t900\tni hao ma",
            "南海\t2087\tnan hai",
            "中国\t129470\tzhong guo",
            "重庆\t3518\tchong qing",
            "重庆\t1000\tzhong qing",
            "先\t1000\txian",
            "西安\t800\txi an",
            "银行\t2000\tyin hang",
            "行走\t1500\txing zou",
            "乐\t500\tle",
            "乐\t400\tyue",
            "测试\t100\tce shi",
            "侧室\t120\tce shi",
            "总\t100\tzong",
            "蓝色\t100\tlan se",
            "男色\t90\tnan se",
            "你\t5000\tni",
            "好\t4000\thao",
            "南\t800\tnan",
            "海\t900\thai",
        };
        entries.AddRange(extraEntries);

        var syllableFrequencies = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var line in entries)
        {
            var parts = line.Split('\t');
            if (parts.Length < 3 || !int.TryParse(parts[1], out var frequency))
            {
                continue;
            }

            foreach (var syllable in parts[2].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                syllableFrequencies[syllable] = syllableFrequencies.GetValueOrDefault(syllable) + Math.Max(1, frequency);
            }
        }

        var syllables = new StringBuilder();
        foreach (var pair in syllableFrequencies.OrderByDescending(pair => pair.Value))
        {
            syllables.Append(pair.Key).Append('\t').Append(pair.Value).Append('\n');
        }

        var lexiconText = new StringBuilder();
        foreach (var line in entries)
        {
            lexiconText.Append(line).Append('\n');
        }

        return PinyinLexicon.Load(
            new StringReader(lexiconText.ToString()),
            new StringReader(syllables.ToString()),
            new StringReader(string.Empty));
    }

    [Fact]
    public void Query_FullPinyin_ReturnsWord()
    {
        var engine = new PinyinEngine(CreateLexicon());

        var result = engine.Query("nihao", 10);

        Assert.Equal("你好", result.Candidates[0].Text);
        Assert.Equal("ni'hao", result.CodeDisplay);
    }

    [Fact]
    public void Query_Abbreviation_ReturnsWord()
    {
        var engine = new PinyinEngine(CreateLexicon());

        var result = engine.Query("nh", 20);

        Assert.Contains(result.Candidates, candidate => candidate.Text == "你好");
    }

    [Fact]
    public void Query_Prefix_ReturnsWord()
    {
        var engine = new PinyinEngine(CreateLexicon());

        var result = engine.Query("nih", 10);

        Assert.Equal("你好", result.Candidates[0].Text);
    }

    [Fact]
    public void Query_ExactMatch_RanksBeforeLongerPrefix()
    {
        var engine = new PinyinEngine(CreateLexicon());

        var result = engine.Query("nihao", 10);

        Assert.Equal("你好", result.Candidates[0].Text);
        Assert.Contains(result.Candidates, candidate => candidate.Text == "你好吗");
    }

    [Theory]
    [InlineData("chongqing", "重庆")]
    [InlineData("zhongqing", "重庆")]
    [InlineData("yinhang", "银行")]
    [InlineData("xingzou", "行走")]
    [InlineData("yue", "乐")]
    public void Query_PolyphonicReadings_AreAllReachable(string input, string expected)
    {
        var engine = new PinyinEngine(CreateLexicon());

        var result = engine.Query(input, 20);

        Assert.Contains(result.Candidates, candidate => candidate.Text == expected);
    }

    [Fact]
    public void Query_FuzzyZhZ_OnlyWhenEnabled()
    {
        var lexicon = CreateLexicon();
        var strict = new PinyinEngine(lexicon).Query("zongguo", 20);
        var fuzzy = new PinyinEngine(lexicon, new FuzzyPinyinOptions { ZhZ = true }).Query("zongguo", 20);

        Assert.DoesNotContain(strict.Candidates, candidate => candidate.Text == "中国");
        Assert.Contains(fuzzy.Candidates, candidate => candidate.Text == "中国");
    }

    [Fact]
    public void Query_FuzzyNL_OnlyWhenEnabled()
    {
        var lexicon = CreateLexicon();
        var strict = new PinyinEngine(lexicon).Query("lanse", 20);
        var fuzzy = new PinyinEngine(lexicon, new FuzzyPinyinOptions { NL = true }).Query("lanse", 20);

        Assert.DoesNotContain(strict.Candidates, candidate => candidate.Text == "男色");
        Assert.Contains(fuzzy.Candidates, candidate => candidate.Text == "男色");
    }

    [Fact]
    public void Query_EmptyInput_ReturnsHint()
    {
        var engine = new PinyinEngine(CreateLexicon());

        var result = engine.Query("", 10);

        Assert.True(result.IsEmpty);
        Assert.Empty(result.Candidates);
        Assert.NotEmpty(result.Hint);
    }

    [Fact]
    public void Query_NoMatch_ReturnsHint()
    {
        var engine = new PinyinEngine(CreateLexicon());

        var result = engine.Query("zzzzzz", 10);

        Assert.Empty(result.Candidates);
        Assert.NotEmpty(result.Hint);
    }

    [Fact]
    public void QueryPage_SlicesCandidates()
    {
        var extras = Enumerable.Range(0, 20)
            .Select(index => $"测{index}\t{100 - index}\tce")
            .ToArray();
        var engine = new PinyinEngine(CreateLexicon(extras));

        var first = engine.QueryPage("ce", 0, 8);
        var last = engine.QueryPage("ce", 99, 8);

        Assert.Equal(3, first.PageCount);
        Assert.Equal(8, first.Items.Count);
        Assert.Equal(0, first.PageIndex);
        Assert.Equal(2, last.PageIndex);
        Assert.Equal(6, last.Items.Count);
        Assert.True(first.HasNext);
        Assert.False(last.HasNext);
    }

    [Fact]
    public void Query_UserFrequency_LiftsWord()
    {
        var lexicon = CreateLexicon();
        var user = new UserPinyinDictionary();
        var engine = new PinyinEngine(lexicon, userDictionary: user);

        var before = engine.Query("ceshi", 10);
        Assert.Equal("侧室", before.Candidates[0].Text);

        for (var index = 0; index < 30; index++)
        {
            user.RecordCommit("测试", "ce shi");
        }

        var after = engine.Query("ceshi", 10);
        Assert.Equal("测试", after.Candidates[0].Text);
        Assert.True(after.Candidates[0].UserCount >= 30);
    }

    [Fact]
    public void Query_CustomUserWord_IsSearchable()
    {
        var lexicon = CreateLexicon();
        var user = new UserPinyinDictionary();
        user.AddWord("喵喵", "miao miao", 3);
        var engine = new PinyinEngine(lexicon, userDictionary: user);

        var result = engine.Query("miaomiao", 10);

        Assert.Contains(result.Candidates, candidate => candidate.Text == "喵喵");
    }

    [Fact]
    public void QueryAssociations_ByFirstChar_ReturnsMultiCharWordsByFrequency()
    {
        var lexicon = CreateLexicon();

        var zhong = lexicon.QueryAssociations('中', 10);
        Assert.Contains("中国", zhong);
        Assert.DoesNotContain("中", zhong); // 单字不作为联想词

        var ni = lexicon.QueryAssociations('你', 10);
        Assert.Equal("你好吗", ni[0]); // 词频 900 > 725
        Assert.Contains("你好", ni);

        var limited = lexicon.QueryAssociations('你', 1);
        Assert.Single(limited);
        Assert.Equal("你好吗", limited[0]);

        Assert.Empty(lexicon.QueryAssociations('不', 10)); // 测试词库无「不」开头词条
    }
}
