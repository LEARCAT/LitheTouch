using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class EnglishPunctuationTests
{
    [Theory]
    [InlineData(',')]
    [InlineData('.')]
    [InlineData(';')]
    [InlineData(':')]
    [InlineData('?')]
    [InlineData('!')]
    [InlineData(')')]
    [InlineData(']')]
    [InlineData('}')]
    [InlineData('%')]
    public void AddsTrailingSpace_ForSentenceAndClausePunctuation(char punctuation)
    {
        Assert.True(EnglishPunctuation.AddsTrailingSpace(punctuation));
        Assert.Equal($"{punctuation} ", EnglishPunctuation.Apply(punctuation.ToString()));
    }

    [Theory]
    [InlineData('(')]
    [InlineData('[')]
    [InlineData('{')]
    [InlineData('"')]
    [InlineData('\'')]
    [InlineData('-')]
    [InlineData('/')]
    [InlineData('@')]
    [InlineData('#')]
    [InlineData('&')]
    [InlineData('*')]
    public void AddsTrailingSpace_DoesNotApplyToWordInternalOrOpeningSymbols(char punctuation)
    {
        Assert.False(EnglishPunctuation.AddsTrailingSpace(punctuation));
        Assert.Equal($"{punctuation}", EnglishPunctuation.Apply(punctuation.ToString()));
    }

    [Theory]
    [InlineData('.', true)]
    [InlineData('!', true)]
    [InlineData('?', true)]
    [InlineData('…', true)]
    [InlineData(',', false)]
    [InlineData(':', false)]
    [InlineData('a', false)]
    public void IsSentenceTerminator_OnlyEndsSentence(char character, bool expected)
    {
        Assert.Equal(expected, EnglishPunctuation.IsSentenceTerminator(character));
    }

    [Theory]
    [InlineData('\'', true)]
    [InlineData('-', true)]
    [InlineData('a', true)]
    [InlineData('Z', true)]
    [InlineData(' ', false)]
    [InlineData('.', false)]
    public void IsWordCharacter_AllowsApostropheAndHyphen(char character, bool expected)
    {
        Assert.Equal(expected, EnglishPunctuation.IsWordCharacter(character));
    }
}
