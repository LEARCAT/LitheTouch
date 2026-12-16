using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class PunctuationServiceTests
{
    [Theory]
    [InlineData(',', "，")]
    [InlineData('.', "。")]
    [InlineData('?', "？")]
    [InlineData('!', "！")]
    [InlineData(':', "：")]
    [InlineData(';', "；")]
    [InlineData('(', "（")]
    [InlineData(')', "）")]
    [InlineData('/', "、")]
    public void ToChinese_MapsCommonPunctuation(char input, string expected)
    {
        Assert.Equal(expected, PunctuationService.ToChinese(input));
    }

    [Theory]
    [InlineData('a')]
    [InlineData('1')]
    [InlineData('#')]
    public void ToChinese_LeavesOtherCharactersUnmapped(char input)
    {
        Assert.Null(PunctuationService.ToChinese(input));
    }

    [Fact]
    public void UsesChinesePunctuation_OnlyForChineseModes()
    {
        Assert.True(PunctuationService.UsesChinesePunctuation(InputMode.Pinyin));
        Assert.True(PunctuationService.UsesChinesePunctuation(InputMode.Stroke));
        Assert.False(PunctuationService.UsesChinesePunctuation(InputMode.EnglishSymbol));
        Assert.False(PunctuationService.UsesChinesePunctuation(InputMode.Handwriting));
    }

    [Fact]
    public void SymbolPanels_AreNotEmpty()
    {
        Assert.Contains("，", PunctuationService.ChineseSymbols);
        Assert.Contains("。", PunctuationService.ChineseSymbols);
        Assert.Contains("@", PunctuationService.AsciiSymbols);
        Assert.Contains("“", PunctuationService.ChineseSymbols);
    }
}
