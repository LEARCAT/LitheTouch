using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class ClipboardGuardTests
{
    [Theory]
    [InlineData("你好")]
    [InlineData("中文，测试。")]
    [InlineData("Hello 世界")]
    [InlineData("😀")]
    [InlineData("，。？！")]
    public void NeedsVerification_TrueForNonAsciiText(string text)
    {
        Assert.True(ClipboardGuard.NeedsVerification(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("12345")]
    [InlineData("HelloWorld")]
    [InlineData("+-*/")]
    [InlineData("abc, .?!")]
    public void NeedsVerification_FalseForAsciiOrEmptyText(string? text)
    {
        Assert.False(ClipboardGuard.NeedsVerification(text));
    }

    [Fact]
    public void IsIntact_ExactMatchOnly()
    {
        Assert.True(ClipboardGuard.IsIntact("你好", "你好"));
        Assert.True(ClipboardGuard.IsIntact("A", "A"));
    }

    [Theory]
    [InlineData("你好", "")]
    [InlineData("你好", null)]
    [InlineData("你好", "旧内容")]
    [InlineData("你好世界", "你好")]
    [InlineData("你好", "你好\n")]
    [InlineData("你好", "你好 ")]
    [InlineData("你好", "????")]
    [InlineData("", "")]
    public void IsIntact_FalseWhenRewrittenOrTruncated(string expected, string? actual)
    {
        Assert.False(ClipboardGuard.IsIntact(expected, actual));
    }
}
