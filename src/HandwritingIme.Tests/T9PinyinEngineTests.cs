using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class T9PinyinEngineTests
{
    private static PinyinLexicon CreateLexicon()
    {
        var entries = new[]
        {
            "你好\t725\tni hao",
            "你\t5000\tni",
            "好\t4000\thao",
            "香\t800\txiang",
            "想\t3000\txiang",
            "张\t1500\tzhang",
            "中国\t129470\tzhong guo",
            "西安\t800\txi an",
            "先\t1000\txian",
        };

        var syllables = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var line in entries)
        {
            var parts = line.Split('\t');
            foreach (var syllable in parts[2].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                syllables[syllable] = syllables.GetValueOrDefault(syllable) + int.Parse(parts[1]);
            }
        }

        var syllableText = NmCompat.Join('\n', syllables.Select(pair => $"{pair.Key}\t{pair.Value}"));
        var lexiconText = NmCompat.Join('\n', entries);

        return PinyinLexicon.Load(
            new StringReader(lexiconText),
            new StringReader(syllableText),
            new StringReader(string.Empty));
    }

    private static T9PinyinEngine CreateEngine(out PinyinEngine pinyin)
    {
        var lexicon = CreateLexicon();
        pinyin = new PinyinEngine(lexicon);
        return new T9PinyinEngine(pinyin, lexicon.SyllableFrequencies);
    }

    [Theory]
    [InlineData("ni", "64")]
    [InlineData("hao", "426")]
    [InlineData("xiang", "94264")]
    [InlineData("zhang", "94264")]
    [InlineData("zhong", "94664")]
    public void ToDigits_MapsLettersToPhoneKeys(string pinyin, string expected)
    {
        Assert.Equal(expected, T9Map.ToDigits(pinyin));
    }

    [Fact]
    public void LettersOf_ReturnsPhoneGroups()
    {
        Assert.Equal("abc", T9Map.LettersOf('2'));
        Assert.Equal("pqrs", T9Map.LettersOf('7'));
        Assert.Equal(string.Empty, T9Map.LettersOf('1'));
    }

    [Fact]
    public void Query_Ni_ReturnsNiCandidates()
    {
        var engine = CreateEngine(out _);

        var result = engine.Query("64", 10);

        Assert.True(result.HasCandidates);
        Assert.Contains(result.Candidates, candidate => candidate.Text == "你");
        Assert.StartsWith("64", result.CodeDisplay);
    }

    [Fact]
    public void Query_AmbiguousDigits_ExposeMultipleSyllableCombinations()
    {
        var engine = CreateEngine(out _);

        // 94264 同时可以切分成 xiang / zhang，两个词库词都应该出现。
        var result = engine.Query("94264", 20);

        Assert.Contains(result.Expansions, expansion => expansion.Pinyin.StartsWith("xiang", StringComparison.Ordinal));
        Assert.Contains(result.Expansions, expansion => expansion.Pinyin.StartsWith("zhang", StringComparison.Ordinal));
        Assert.Contains(result.Candidates, candidate => candidate.Text == "香");
        Assert.Contains(result.Candidates, candidate => candidate.Text == "张");
    }

    [Fact]
    public void Query_PrefixDigits_StillReturnsCandidates()
    {
        var engine = CreateEngine(out _);

        // 6 是 ni / mo / ou … 的首位，应按半截音节做前缀匹配。
        var result = engine.Query("6", 10);

        Assert.True(result.HasCandidates);
        Assert.Contains(result.Expansions, expansion => expansion.IsPartial);
    }

    [Fact]
    public void Query_UnmappedDigits_ReturnsEmptyWithHint()
    {
        var engine = CreateEngine(out _);

        var result = engine.Query("1", 10);

        Assert.False(result.HasCandidates);
        Assert.Equal(string.Empty, result.Digits);
        Assert.NotEmpty(result.Hint);
    }

    [Fact]
    public void Query_ImpossibleDigits_ReturnsEmpty()
    {
        var engine = CreateEngine(out _);

        var result = engine.Query("2222", 10);

        Assert.False(result.HasCandidates);
        Assert.NotEmpty(result.Hint);
    }

    [Fact]
    public void Query_RespectsMaxCandidates()
    {
        var engine = CreateEngine(out _);

        var result = engine.Query("94264", 2);

        Assert.True(result.Candidates.Count <= 2);
    }

    [Fact]
    public void RealLexicon_64426_PrefersNiHao()
    {
        var lexicon = PinyinLexicon.Instance;
        var engine = new T9PinyinEngine(new PinyinEngine(lexicon), lexicon.SyllableFrequencies);

        var result = engine.Query("64426", 8);

        Assert.True(result.HasCandidates);
        Assert.Equal("你好", result.Candidates[0].Text);
        Assert.Contains("ni'hao", result.CodeDisplay);
    }

    [Fact]
    public void Query_64426_PrefersFrequentWordAndShowsItsPinyin()
    {
        var entries = new[]
        {
            "你好\t90000\tni hao",
            "你敢\t8000\tni gan",
            "你搞\t7000\tni gao",
            "米糕\t500\tmi gao",
            "蜜柑\t300\tmi gan",
            "密函\t150\tmi han",
            "你\t5000\tni",
            "好\t4000\thao",
            "米\t900\tmi",
        };

        // 单字频故意让 han 高于 hao，模拟旧逻辑把 64426 误判成 ni'han 的场景。
        var syllables = NmCompat.Join('\n', new[]
        {
            "ni\t5000",
            "hao\t100",
            "han\t9000",
            "gan\t4000",
            "gao\t3000",
            "mi\t2000",
        });
        var lexicon = PinyinLexicon.Load(
            new StringReader(NmCompat.Join('\n', entries)),
            new StringReader(syllables),
            new StringReader(string.Empty));
        var engine = new T9PinyinEngine(new PinyinEngine(lexicon), lexicon.SyllableFrequencies);

        var result = engine.Query("64426", 10);

        Assert.True(result.HasCandidates);
        Assert.Equal("你好", result.Candidates[0].Text);
        Assert.Contains("ni'hao", result.CodeDisplay);
        Assert.Contains(result.Candidates, candidate => candidate.Text == "你敢");
        Assert.Contains(result.Candidates, candidate => candidate.Text == "米糕");
    }

    [Theory]
    [InlineData("6a4", "64")]
    [InlineData("64 ", "64")]
    [InlineData("064", "64")]
    [InlineData("1-2", "2")]
    public void Normalize_KeepsOnlyTwoToNine(string input, string expected)
    {
        Assert.Equal(expected, T9PinyinEngine.Normalize(input));
    }
}
