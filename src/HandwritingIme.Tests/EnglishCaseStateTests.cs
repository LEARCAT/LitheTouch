using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class EnglishCaseStateTests
{
    [Fact]
    public void SentenceStart_LowercaseTypingIsCapitalized()
    {
        var state = new EnglishCaseState();
        state.AppendLetter(isUpper: false);

        Assert.Equal(EnglishCaseMode.Capitalized, state.Mode);
        Assert.Equal("Hello", state.Apply("hello"));
    }

    [Fact]
    public void MidSentence_LowercaseTypingStaysLower()
    {
        var state = new EnglishCaseState();
        state.NotifyCommitted("hello ");
        state.AppendLetter(isUpper: false);

        Assert.Equal(EnglishCaseMode.Lower, state.Mode);
        Assert.Equal("world", state.Apply("world"));
    }

    [Fact]
    public void ShiftFirstLetter_IsCapitalizedWithoutForcingAllCaps()
    {
        var state = new EnglishCaseState();
        state.NotifyCommitted("hello ");
        state.AppendLetter(isUpper: true);
        state.AppendLetter(isUpper: false);
        state.AppendLetter(isUpper: false);

        Assert.Equal(EnglishCaseMode.Capitalized, state.Mode);
        Assert.Equal("World", state.Apply("world"));
    }

    [Fact]
    public void SingleShiftLetter_IsCapitalizedNotAllCaps()
    {
        var state = new EnglishCaseState();
        state.AppendLetter(isUpper: true);

        Assert.Equal(EnglishCaseMode.Capitalized, state.Mode);
        Assert.Equal("Hello", state.Apply("hello"));
    }

    [Fact]
    public void AllCapsTyping_StaysAllCaps()
    {
        var state = new EnglishCaseState();
        state.AppendLetter(isUpper: true);
        state.AppendLetter(isUpper: true);
        state.AppendLetter(isUpper: true);

        Assert.Equal(EnglishCaseMode.Upper, state.Mode);
        Assert.Equal("HELLO", state.Apply("hello"));
    }

    [Fact]
    public void CapsLock_ForcesUpperEvenForLowercaseLetters()
    {
        var state = new EnglishCaseState { CapsLock = true };
        state.AppendLetter(isUpper: false);

        Assert.Equal(EnglishCaseMode.Upper, state.Mode);
        Assert.Equal("DON'T", state.Apply("don't"));
    }

    [Fact]
    public void SentenceCapitalizationDisabled_KeepsLowercase()
    {
        var state = new EnglishCaseState(sentenceCapitalization: false);
        state.AppendLetter(isUpper: false);

        Assert.Equal(EnglishCaseMode.Lower, state.Mode);
        Assert.Equal("hello", state.Apply("hello"));
    }

    [Theory]
    [InlineData("done. ")]
    [InlineData("done! ")]
    [InlineData("done? ")]
    public void NotifyCommitted_TerminatorsRestoreSentenceStart(string text)
    {
        var state = new EnglishCaseState();
        state.NotifyCommitted("word ");
        state.NotifyCommitted(text);

        Assert.True(state.SentenceStart);
    }

    [Fact]
    public void NotifyCommitted_WordClearsSentenceStart()
    {
        var state = new EnglishCaseState();
        state.NotifyCommitted("hello ");

        Assert.False(state.SentenceStart);
    }

    [Fact]
    public void NotifyCommitted_CommaKeepsSentenceMiddle()
    {
        var state = new EnglishCaseState();
        state.NotifyCommitted("hello, ");

        Assert.False(state.SentenceStart);
    }

    [Fact]
    public void ApplyToTyped_OnlyCapitalizesFirstLetterAtSentenceStart()
    {
        var state = new EnglishCaseState();

        Assert.Equal("Hello", state.ApplyToTyped("hello"));

        state.NotifyCommitted("hello ");
        Assert.Equal("iPhone", state.ApplyToTyped("iPhone"));
        Assert.Equal("hello", state.ApplyToTyped("hello"));
    }

    [Fact]
    public void ResetSession_ReturnsToSentenceStart()
    {
        var state = new EnglishCaseState();
        state.NotifyCommitted("word ");
        Assert.False(state.SentenceStart);

        state.ResetSession();

        Assert.True(state.SentenceStart);
        Assert.False(state.HasLetters);
    }
}
