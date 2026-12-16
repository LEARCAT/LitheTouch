using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class EnglishLexiconTests
{
    private const string SampleData =
        "the\t1000\n" +
        "they\t900\n" +
        "their\t800\n" +
        "help\t700\n" +
        "hello\t500\n" +
        "don't\t600\n" +
        "well-known\t50\n" +
        "a\t950\n" +
        "i\t100\n";

    private static EnglishLexicon CreateLexicon() => EnglishLexicon.Load(new StringReader(SampleData));

    [Fact]
    public void Search_ReturnsPrefixMatchesByFrequency()
    {
        var lexicon = CreateLexicon();

        var matches = lexicon.Search("the", 5);

        Assert.Equal(new[] { "the", "they", "their" }, matches.Select(word => word.Text));
    }

    [Fact]
    public void Search_PrefersHigherFrequencyFirst()
    {
        var lexicon = CreateLexicon();

        var matches = lexicon.Search("hel", 8);

        Assert.Equal(new[] { "help", "hello" }, matches.Select(word => word.Text));
    }

    [Fact]
    public void Search_KeepsApostropheAndHyphenInsideWord()
    {
        var lexicon = CreateLexicon();

        Assert.Contains(lexicon.Search("don", 8), word => word.Text == "don't");
        Assert.Contains(lexicon.Search("well-", 8), word => word.Text == "well-known");
        Assert.Contains(lexicon.Search("don'", 8), word => word.Text == "don't");
    }

    [Fact]
    public void Search_IsCaseInsensitive()
    {
        var lexicon = CreateLexicon();

        Assert.Contains(lexicon.Search("HEL", 8), word => word.Text == "hello");
    }

    [Fact]
    public void Search_UnknownOrInvalidPrefixReturnsEmpty()
    {
        var lexicon = CreateLexicon();

        Assert.Empty(lexicon.Search("xyz", 8));
        Assert.Empty(lexicon.Search("he llo", 8));
        Assert.Empty(lexicon.Search(string.Empty, 8));
    }

    [Fact]
    public void Lookup_NormalizesCase()
    {
        var lexicon = CreateLexicon();

        Assert.Equal(1000, lexicon.Frequency("THE"));
        Assert.True(lexicon.Contains("Hello"));
        Assert.Null(lexicon.Lookup("missing"));
    }

    [Theory]
    [InlineData("hello", true)]
    [InlineData("don't", true)]
    [InlineData("well-known", true)]
    [InlineData("a", true)]
    [InlineData("Hello", false)]
    [InlineData("he llo", false)]
    [InlineData("hello!", false)]
    [InlineData("", false)]
    public void IsValidWord_EnforcesAsciiWordShape(string word, bool expected)
    {
        Assert.Equal(expected, EnglishLexicon.IsValidWord(word));
    }

    [Fact]
    public void EmbeddedLexicon_LoadsAndCompletesCommonWords()
    {
        var lexicon = EnglishLexicon.Instance;

        Assert.True(lexicon.WordCount > 50_000, $"内嵌词库词条过少：{lexicon.WordCount}");
        Assert.Contains(lexicon.Search("hel", 8), word => word.Text == "hello");
        Assert.Contains(lexicon.Search("don", 8), word => word.Text == "don't");
        Assert.Contains(lexicon.Search("well-", 8), word => word.Text == "well-known");
    }
}
