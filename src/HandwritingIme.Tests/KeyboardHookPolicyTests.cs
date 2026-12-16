using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class KeyboardHookPolicyTests
{
    private static KeyboardHookState State(
        InputMode mode = InputMode.Handwriting,
        bool visible = true,
        bool hasCode = false,
        int candidates = 0,
        int pages = 1,
        KeyboardHookMode hookMode = KeyboardHookMode.Minimal,
        bool commaPaging = true)
        => new(hookMode, visible, mode, hasCode, candidates > 0, candidates, pages, commaPaging);

    [Fact]
    public void HiddenPad_NeverInstallsHook()
    {
        Assert.False(KeyboardHookPolicy.ShouldInstall(KeyboardHookMode.Minimal, padVisible: false));
        Assert.True(KeyboardHookPolicy.ShouldInstall(KeyboardHookMode.Minimal, padVisible: true));
        Assert.False(KeyboardHookPolicy.ShouldInstall(KeyboardHookMode.Off, padVisible: true));
    }

    [Fact]
    public void HiddenPad_PassesEverythingThrough()
    {
        var state = State(visible: false, hasCode: true, candidates: 8);

        Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(state, 0x41));
        Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(state, KeyboardHookPolicy.VkEscape));
        Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(state, KeyboardHookPolicy.VkBack));
    }

    [Fact]
    public void OffMode_PassesEverythingThrough()
    {
        var state = State(hookMode: KeyboardHookMode.Off, hasCode: true, candidates: 8);

        Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(state, KeyboardHookPolicy.VkEscape));
        Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(state, KeyboardHookPolicy.VkBack));
    }

    [Theory]
    [InlineData(InputMode.Handwriting)]
    [InlineData(InputMode.Pinyin)]
    [InlineData(InputMode.Stroke)]
    [InlineData(InputMode.EnglishSymbol)]
    public void PrintableLetters_AreNeverSwallowedByDefault(InputMode mode)
    {
        var state = State(mode: mode, hasCode: true, candidates: 8);

        for (var key = KeyboardHookPolicy.VkA; key <= KeyboardHookPolicy.VkZ; key++)
        {
            Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(state, key));
        }
    }

    [Fact]
    public void CaptureLettersMode_OnlyInterceptsLettersInCodeModes()
    {
        var pinyin = State(mode: InputMode.Pinyin, hookMode: KeyboardHookMode.CaptureLetters);

        Assert.Equal(KeyDisposition.Intercept, KeyboardHookPolicy.Decide(pinyin, 0x41));
        Assert.Equal(
            KeyDisposition.PassThrough,
            KeyboardHookPolicy.Decide(State(mode: InputMode.Handwriting, hookMode: KeyboardHookMode.CaptureLetters), 0x41));
    }

    [Fact]
    public void ModifierCombinations_AlwaysGoToTarget()
    {
        var state = State(mode: InputMode.Pinyin, hasCode: true, candidates: 8);

        Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(state, 0x43, control: true));
        Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(state, 0x41, alt: true));
        Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(state, 0x41, win: true));
        Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(state, 0x5A, control: true));
    }

    [Fact]
    public void Escape_IsInterceptedWhileVisible()
    {
        Assert.Equal(
            KeyDisposition.Intercept,
            KeyboardHookPolicy.Decide(State(mode: InputMode.Pinyin), KeyboardHookPolicy.VkEscape));
    }

    [Fact]
    public void Backspace_OnlyInterceptedWithPendingCode()
    {
        Assert.Equal(
            KeyDisposition.PassThrough,
            KeyboardHookPolicy.Decide(State(mode: InputMode.Pinyin), KeyboardHookPolicy.VkBack));

        Assert.Equal(
            KeyDisposition.Intercept,
            KeyboardHookPolicy.Decide(State(mode: InputMode.Pinyin, hasCode: true), KeyboardHookPolicy.VkBack));

        // 手写模式没有编码，退格属于目标窗口（撤销笔画走工具栏 / 虚拟键盘）。
        Assert.Equal(
            KeyDisposition.PassThrough,
            KeyboardHookPolicy.Decide(State(mode: InputMode.Handwriting, hasCode: true), KeyboardHookPolicy.VkBack));
    }

    [Fact]
    public void CandidateDigits_OnlyInterceptedWhenTheySelectSomething()
    {
        var state = State(mode: InputMode.Pinyin, candidates: 3);

        Assert.Equal(KeyDisposition.Intercept, KeyboardHookPolicy.Decide(state, 0x31));
        Assert.Equal(KeyDisposition.Intercept, KeyboardHookPolicy.Decide(state, 0x33));
        Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(state, 0x34));
        Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(state, 0x30));
    }

    [Fact]
    public void Digits_PassThroughWithoutCandidates()
    {
        var state = State(mode: InputMode.Pinyin, hasCode: true);

        for (var key = 0x30; key <= 0x39; key++)
        {
            Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(state, key));
        }
    }

    [Fact]
    public void PageKeys_OnlyInterceptedWithMultiplePages()
    {
        var singlePage = State(mode: InputMode.Pinyin, candidates: 8, pages: 1);
        var multiPage = State(mode: InputMode.Pinyin, candidates: 8, pages: 3);

        Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(singlePage, KeyboardHookPolicy.VkRight));
        Assert.Equal(KeyDisposition.Intercept, KeyboardHookPolicy.Decide(multiPage, KeyboardHookPolicy.VkRight));
        Assert.Equal(KeyDisposition.Intercept, KeyboardHookPolicy.Decide(multiPage, KeyboardHookPolicy.VkLeftBracket));
    }

    [Fact]
    public void CommaPeriodPaging_RespectsSetting()
    {
        var commaMode = State(mode: InputMode.Pinyin, candidates: 8, pages: 3, commaPaging: false);

        Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(commaMode, KeyboardHookPolicy.VkComma));
        Assert.Equal(
            KeyDisposition.Intercept,
            KeyboardHookPolicy.Decide(State(mode: InputMode.Pinyin, candidates: 8, pages: 3), KeyboardHookPolicy.VkComma));
    }

    [Fact]
    public void Space_OnlyInterceptedWhileComposing()
    {
        Assert.Equal(
            KeyDisposition.PassThrough,
            KeyboardHookPolicy.Decide(State(mode: InputMode.Handwriting), KeyboardHookPolicy.VkSpace));

        Assert.Equal(
            KeyDisposition.Intercept,
            KeyboardHookPolicy.Decide(State(mode: InputMode.Handwriting, candidates: 2), KeyboardHookPolicy.VkSpace));

        Assert.Equal(
            KeyDisposition.Intercept,
            KeyboardHookPolicy.Decide(State(mode: InputMode.Pinyin, hasCode: true), KeyboardHookPolicy.VkSpace));
    }

    [Fact]
    public void Enter_OnlyInterceptedInCodeModeWithCode()
    {
        Assert.Equal(
            KeyDisposition.PassThrough,
            KeyboardHookPolicy.Decide(State(mode: InputMode.Handwriting), KeyboardHookPolicy.VkReturn));

        Assert.Equal(
            KeyDisposition.Intercept,
            KeyboardHookPolicy.Decide(State(mode: InputMode.Pinyin, hasCode: true), KeyboardHookPolicy.VkReturn));
    }

    [Fact]
    public void UnknownKeys_PassThrough()
    {
        var state = State(mode: InputMode.Pinyin, hasCode: true, candidates: 8, pages: 2);

        Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(state, KeyboardHookPolicy.VkTab));
        Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(state, 0x2E)); // Delete
        Assert.Equal(KeyDisposition.PassThrough, KeyboardHookPolicy.Decide(state, 0x21)); // PageUp
    }
}
