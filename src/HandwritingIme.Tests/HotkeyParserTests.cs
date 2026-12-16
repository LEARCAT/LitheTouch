using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class HotkeyParserTests
{
    [Fact]
    public void TryParse_CtrlAltH_ReturnsGesture()
    {
        Assert.True(HotkeyParser.TryParse("Ctrl+Alt+H", out var gesture, out _));

        Assert.NotNull(gesture);
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Alt, gesture!.Modifiers);
        Assert.Equal(0x48, gesture.VirtualKey);
    }

    [Fact]
    public void TryParse_IsCaseAndSpaceInsensitive()
    {
        Assert.True(HotkeyParser.TryParse("  ctrl +  SHIFT + f9 ", out var gesture, out _));

        Assert.NotNull(gesture);
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Shift, gesture!.Modifiers);
        Assert.Equal(0x78, gesture.VirtualKey); // F9
    }

    [Fact]
    public void Format_ProducesCanonicalText()
    {
        var gesture = new HotkeyGesture(
            HotkeyModifiers.Win | HotkeyModifiers.Shift | HotkeyModifiers.Control | HotkeyModifiers.Alt,
            0x41);

        Assert.Equal("Ctrl+Alt+Shift+Win+A", HotkeyParser.Format(gesture));
    }

    [Fact]
    public void Format_AndParse_RoundTrip()
    {
        var original = HotkeyParser.Parse("Alt+Shift+D");
        var roundTripped = HotkeyParser.Parse(HotkeyParser.Format(original));

        Assert.True(HotkeyParser.AreEquivalent(original, roundTripped));
        Assert.Equal("Alt+Shift+D", HotkeyParser.Format(roundTripped));
    }

    [Theory]
    [InlineData("H")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+UnknownKey")]
    [InlineData("")]
    [InlineData("   ")]
    public void TryParse_RejectsInvalidText(string text)
    {
        Assert.False(HotkeyParser.TryParse(text, out var gesture, out var error));
        Assert.Null(gesture);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Parse_ThrowsForInvalidText()
    {
        Assert.Throws<HotkeyParser.HotkeyParseException>(() => HotkeyParser.Parse("NoModifier"));
    }

    [Theory]
    [InlineData("Space", 0x20)]
    [InlineData("PgUp", 0x21)]
    [InlineData("Enter", 0x0D)]
    [InlineData("Escape", 0x1B)]
    public void TryParse_NamedKeys_MapToVirtualKeys(string keyName, int expected)
    {
        Assert.True(HotkeyParser.TryParse($"Ctrl+{keyName}", out var gesture, out _));
        Assert.Equal(expected, gesture!.VirtualKey);
    }

    [Fact]
    public void AreEquivalent_IgnoresModifierOrder()
    {
        var a = HotkeyParser.Parse("Ctrl+Alt+H");
        var b = HotkeyParser.Parse("Alt+Ctrl+H");

        Assert.True(HotkeyParser.AreEquivalent(a, b));
    }

    [Fact]
    public void AreEquivalent_DifferentKey_ReturnsFalse()
    {
        var a = HotkeyParser.Parse("Ctrl+Alt+H");
        var b = HotkeyParser.Parse("Ctrl+Alt+J");

        Assert.False(HotkeyParser.AreEquivalent(a, b));
    }

    [Fact]
    public void GetKeyName_ReturnsReadableNames()
    {
        Assert.Equal("H", HotkeyParser.GetKeyName(0x48));
        Assert.Equal("7", HotkeyParser.GetKeyName(0x37));
        Assert.Equal("F12", HotkeyParser.GetKeyName(0x7B));
        Assert.Equal("Space", HotkeyParser.GetKeyName(0x20));
    }
}
