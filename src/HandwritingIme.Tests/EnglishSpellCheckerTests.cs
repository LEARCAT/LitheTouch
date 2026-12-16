using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class EnglishSpellCheckerTests
{
    private static readonly EnglishLexicon Lexicon = EnglishLexicon.Load(new StringReader(
        "the\t10000\n" +
        "then\t9000\n" +
        "than\t8000\n" +
        "ten\t7000\n" +
        "hello\t5000\n" +
        "help\t4000\n" +
        "receive\t3000\n" +
        "believe\t2000\n" +
        "world\t1500\n" +
        "word\t1200\n"));

    private static EnglishSpellChecker CreateChecker() => new(Lexicon);

    [Fact]
    public void Transposition_TehBecomesThe()
    {
        var suggestions = CreateChecker().Suggest("teh", 8);

        Assert.Equal("the", suggestions[0].Text);
    }

    [Fact]
    public void Transposition_RecieveBecomesReceive()
    {
        var suggestions = CreateChecker().Suggest("recieve", 8);

        Assert.Equal("receive", suggestions[0].Text);
    }

    [Fact]
    public void Insertion_FindsHelloAndHelpForHelo()
    {
        var suggestions = CreateChecker().Suggest("helo", 8).Select(item => item.Text).ToArray();

        Assert.Contains("hello", suggestions);
        Assert.Contains("help", suggestions);
    }

    [Fact]
    public void Substitution_FindsWorldForWirld()
    {
        var suggestions = CreateChecker().Suggest("wirld", 8).Select(item => item.Text).ToArray();

        Assert.Contains("world", suggestions);
    }

    [Fact]
    public void NoSuggestionForGibberish()
    {
        Assert.Empty(CreateChecker().Suggest("zzzzzz", 8));
    }

    [Fact]
    public void ShortInputHasNoSuggestion()
    {
        Assert.Empty(CreateChecker().Suggest("a", 8));
    }

    [Fact]
    public void SuggestionsAreAlwaysKnownWords()
    {
        var suggestions = CreateChecker().Suggest("teh", 8);

        Assert.All(suggestions, item => Assert.True(Lexicon.Contains(item.Text)));
    }
}
