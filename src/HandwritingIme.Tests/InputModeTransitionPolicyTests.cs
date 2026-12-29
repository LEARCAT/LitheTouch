using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class InputModeTransitionPolicyTests
{
    [Theory]
    [InlineData(InputMode.Pinyin, true)]
    [InlineData(InputMode.Stroke, true)]
    [InlineData(InputMode.Handwriting, true)]
    [InlineData(InputMode.Numbers, true)]
    [InlineData(InputMode.EnglishSymbol, false)]
    public void LeavingEnglishMode_ClearsWordSubState(InputMode target, bool expected)
    {
        Assert.Equal(expected, InputModeTransitionPolicy.ShouldClearEnglishWordMode(target));
    }

    [Fact]
    public void FirstModeTab_RestoresEnglishFromSecondaryFace()
    {
        Assert.Equal(
            InputMode.EnglishSymbol,
            InputModeTransitionPolicy.ResolveFirstModeTabTarget(InputMode.EnglishSymbol, firstTabActive: false));
        Assert.Equal(
            InputMode.Pinyin,
            InputModeTransitionPolicy.ResolveFirstModeTabTarget(InputMode.EnglishSymbol, firstTabActive: true));
        Assert.Equal(
            InputMode.Pinyin,
            InputModeTransitionPolicy.ResolveFirstModeTabTarget(InputMode.Pinyin, firstTabActive: true));
        Assert.Equal(
            InputMode.Pinyin,
            InputModeTransitionPolicy.ResolveFirstModeTabTarget(InputMode.Stroke, firstTabActive: false));
    }

    [Fact]
    public void LanguageToggleClick_UsesCurrentModeNotStaleWordState()
    {
        // 拼音态即使残留 wordMode=true，也必须直接切到英文，不能被吞掉。
        Assert.Equal(
            InputModeTransitionPolicy.LanguageToggleAction.ToggleLanguage,
            InputModeTransitionPolicy.DecideLanguageToggleClick(InputMode.Pinyin, isEnglishWordMode: true, clickPending: false));
        Assert.Equal(
            InputModeTransitionPolicy.LanguageToggleAction.ToggleLanguage,
            InputModeTransitionPolicy.DecideLanguageToggleClick(InputMode.Handwriting, isEnglishWordMode: false, clickPending: true));

        Assert.Equal(
            InputModeTransitionPolicy.LanguageToggleAction.DoubleClickPending,
            InputModeTransitionPolicy.DecideLanguageToggleClick(InputMode.EnglishSymbol, isEnglishWordMode: false, clickPending: false));
        Assert.Equal(
            InputModeTransitionPolicy.LanguageToggleAction.ToggleWordMode,
            InputModeTransitionPolicy.DecideLanguageToggleClick(InputMode.EnglishSymbol, isEnglishWordMode: false, clickPending: true));
        Assert.Equal(
            InputModeTransitionPolicy.LanguageToggleAction.ToggleWordMode,
            InputModeTransitionPolicy.DecideLanguageToggleClick(InputMode.EnglishSymbol, isEnglishWordMode: true, clickPending: false));
    }

    [Fact]
    public void PendingLanguageToggle_DoesNotFireAfterModeChanged()
    {
        Assert.True(InputModeTransitionPolicy.ShouldApplyPendingLanguageToggle(InputMode.EnglishSymbol));
        Assert.False(InputModeTransitionPolicy.ShouldApplyPendingLanguageToggle(InputMode.Pinyin));
        Assert.False(InputModeTransitionPolicy.ShouldApplyPendingLanguageToggle(InputMode.Stroke));
        Assert.False(InputModeTransitionPolicy.ShouldApplyPendingLanguageToggle(InputMode.Handwriting));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(50, true)]
    [InlineData(259, true)]
    [InlineData(260, false)]
    [InlineData(1000, false)]
    [InlineData(-1, false)]
    public void RapidRepeatAfterEnteringEnglish_IsIgnoredOnlyWithinGuardWindow(long elapsedMs, bool expected)
    {
        Assert.Equal(
            expected,
            InputModeTransitionPolicy.ShouldIgnoreRapidRepeatAfterEnteringEnglish(elapsedMs));
    }
}
