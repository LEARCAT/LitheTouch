using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class EnglishEngineTests
{
    private static readonly EnglishLexicon Lexicon = EnglishLexicon.Load(new StringReader(
        "help\t1000\n" +
        "hello\t800\n" +
        "held\t600\n" +
        "don't\t900\n" +
        "done\t700\n" +
        "donate\t500\n" +
        "well-known\t50\n" +
        "the\t10000\n" +
        "then\t9000\n" +
        "receive\t3000\n"));

    [Fact]
    public void Query_CompletesPrefixByFrequency()
    {
        var engine = new EnglishEngine(Lexicon);

        var result = engine.Query("hel", maxCandidates: 8);

        Assert.False(result.IsCorrection);
        Assert.Equal(new[] { "help", "hello", "held" }, result.Candidates.Select(item => item.Text));
    }

    [Fact]
    public void Query_IsCaseInsensitiveAndReturnsLowercase()
    {
        var engine = new EnglishEngine(Lexicon);

        var result = engine.Query("HEL", maxCandidates: 8);

        Assert.All(result.Candidates, item => Assert.Equal(item.Text.ToLowerInvariant(), item.Text));
        Assert.Contains(result.Candidates, item => item.Text == "hello");
    }

    [Fact]
    public void Query_ExactWordRanksBeforeLongerCompletions()
    {
        var lexicon = EnglishLexicon.Load(new StringReader(
            "don\t100\n" +
            "done\t9000\n" +
            "donate\t500\n"));
        var engine = new EnglishEngine(lexicon);

        var result = engine.Query("don", maxCandidates: 8);

        Assert.Equal("don", result.Candidates[0].Text);
    }

    [Fact]
    public void Query_RespectsMaxCandidates()
    {
        var engine = new EnglishEngine(Lexicon);

        Assert.Equal(2, engine.Query("hel", maxCandidates: 2).Candidates.Count);
    }

    [Fact]
    public void Query_CompletionDisabledReturnsNoCandidates()
    {
        var engine = new EnglishEngine(Lexicon);
        var options = new EnglishInputOptions(CompletionEnabled: false);

        var result = engine.Query("hel", options);

        Assert.Empty(result.Candidates);
        Assert.False(string.IsNullOrEmpty(result.Hint));
    }

    [Fact]
    public void Query_FallsBackToSpellingCorrection()
    {
        var engine = new EnglishEngine(Lexicon);

        var result = engine.Query("teh", new EnglishInputOptions(AutoCorrect: true));

        Assert.True(result.IsCorrection);
        Assert.Equal("the", result.Candidates[0].Text);
    }

    [Fact]
    public void Query_AutoCorrectDisabledReturnsEmpty()
    {
        var engine = new EnglishEngine(Lexicon);

        var result = engine.Query("teh", new EnglishInputOptions(AutoCorrect: false));

        Assert.False(result.HasCandidates);
        Assert.False(result.IsCorrection);
    }

    [Fact]
    public void UserWord_IsSurfacedFirstNextTime()
    {
        var dictionary = new UserEnglishDictionary();
        dictionary.AddWord("helicoptercustom", 3);
        var engine = new EnglishEngine(Lexicon, dictionary);

        var result = engine.Query("hel", maxCandidates: 8);

        Assert.Equal("helicoptercustom", result.Candidates[0].Text);
    }

    [Fact]
    public void UserWord_BoostsExistingLexiconWord()
    {
        var dictionary = new UserEnglishDictionary();
        dictionary.AddWord("hello", 4);
        var engine = new EnglishEngine(Lexicon, dictionary);

        var result = engine.Query("hel", maxCandidates: 8);

        Assert.Equal("hello", result.Candidates[0].Text);
        Assert.Equal(4, result.Candidates[0].UserCount);
    }

    [Fact]
    public void UserWord_SurvivesSaveAndReload()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hwime-english-{Guid.NewGuid():N}.json");
        try
        {
            var first = new UserEnglishDictionary(path);
            first.RecordCommit("HashiCorp", 2);
            first.RecordCommit("don't");
            Assert.True(first.Save(), first.LastError);

            var second = new UserEnglishDictionary(path);
            Assert.True(second.Load(), second.LastError);

            Assert.Equal(2, second.GetCount("hashicorp"));
            Assert.Equal(1, second.GetCount("DON'T"));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void UserDictionary_IgnoresInvalidWords()
    {
        var dictionary = new UserEnglishDictionary();
        dictionary.RecordCommit("hello world");
        dictionary.RecordCommit("中文");
        dictionary.RecordCommit(string.Empty);

        Assert.Equal(0, dictionary.Count);
    }
}
