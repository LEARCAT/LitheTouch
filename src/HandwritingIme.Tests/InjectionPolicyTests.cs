using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class InjectionPolicyTests
{
    private static InjectionContext Context(
        InjectionMethod method = InjectionMethod.Auto,
        string text = "你好",
        bool hasTarget = true,
        bool targetElevated = false,
        bool appElevated = false,
        bool sendInputFailed = false)
        => new(text, method, hasTarget, targetElevated, appElevated, sendInputFailed);

    [Fact]
    public void Auto_WithValidTarget_UsesSendInput()
    {
        var plan = InjectionPolicy.Decide(Context());

        Assert.Equal(InjectionChannel.SendInput, plan.Channel);
        Assert.True(plan.CanInject);
    }

    [Fact]
    public void Auto_WithoutTarget_FallsBackToClipboard()
    {
        var plan = InjectionPolicy.Decide(Context(hasTarget: false));

        Assert.Equal(InjectionChannel.Clipboard, plan.Channel);
        Assert.Equal(InjectionPolicy.ReasonNoTarget, plan.Reason);
    }

    [Fact]
    public void Auto_ElevatedTargetWithoutElevatedApp_FallsBackToClipboard()
    {
        var plan = InjectionPolicy.Decide(Context(targetElevated: true, appElevated: false));

        Assert.Equal(InjectionChannel.Clipboard, plan.Channel);
        Assert.Equal(InjectionPolicy.ReasonElevatedTarget, plan.Reason);
    }

    [Fact]
    public void Auto_BothElevated_UsesSendInput()
    {
        var plan = InjectionPolicy.Decide(Context(targetElevated: true, appElevated: true));

        Assert.Equal(InjectionChannel.SendInput, plan.Channel);
    }

    [Fact]
    public void SendInput_AfterFailure_FallsBackToClipboard()
    {
        var plan = InjectionPolicy.Decide(Context(method: InjectionMethod.SendInput, sendInputFailed: true));

        Assert.Equal(InjectionChannel.Clipboard, plan.Channel);
        Assert.Equal(InjectionPolicy.ReasonSendInputFailed, plan.Reason);
    }

    [Fact]
    public void ForcedClipboard_AlwaysUsesClipboard()
    {
        var plan = InjectionPolicy.Decide(Context(method: InjectionMethod.Clipboard));

        Assert.Equal(InjectionChannel.Clipboard, plan.Channel);
        Assert.Equal(InjectionPolicy.ReasonForcedClipboard, plan.Reason);
    }

    [Fact]
    public void ForcedSendInput_WithoutTarget_FallsBackToClipboard()
    {
        var plan = InjectionPolicy.Decide(Context(method: InjectionMethod.SendInput, hasTarget: false));

        Assert.Equal(InjectionChannel.Clipboard, plan.Channel);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void EmptyText_ProducesNoneChannel(string? text)
    {
        var plan = InjectionPolicy.Decide(Context(text: text!));

        Assert.Equal(InjectionChannel.None, plan.Channel);
        Assert.False(plan.CanInject);
        Assert.Equal(InjectionPolicy.ReasonEmptyText, plan.Reason);
    }

    [Fact]
    public void WhitespaceOnlyText_IsStillInjectable()
    {
        var plan = InjectionPolicy.Decide(Context(text: " "));

        Assert.Equal(InjectionChannel.SendInput, plan.Channel);
        Assert.True(plan.CanInject);
    }

    [Theory]
    [InlineData("你好", true)]
    [InlineData(" a ", true)]
    [InlineData(" ", true)]
    [InlineData("\r\n\t", true)]
    [InlineData("", false)]
    public void IsTextInjectable_DetectsBlankText(string text, bool expected)
    {
        Assert.Equal(expected, InjectionPolicy.IsTextInjectable(text));
    }
}
