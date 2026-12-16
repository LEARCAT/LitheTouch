using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class SpeechPostProcessorTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Process_EmptyInput_ReturnsEmpty(string? input)
    {
        Assert.Equal(string.Empty, SpeechPostProcessor.Process(input, isFinal: true));
    }

    [Fact]
    public void Process_TrimsAndCollapsesSpacesBetweenChinese()
    {
        var result = SpeechPostProcessor.Process("  今天  天气 不错  ", isFinal: true);

        Assert.Equal("今天天气不错。", result);
    }

    [Fact]
    public void Process_ConvertsAsciiPunctuationInChineseContext()
    {
        var result = SpeechPostProcessor.Process("你好,世界.", isFinal: true);

        Assert.Equal("你好，世界。", result);
    }

    [Fact]
    public void Process_KeepsDecimalPointAndChineseDigitsTight()
    {
        var result = SpeechPostProcessor.Process("圆周率是3.14", isFinal: true);

        Assert.Equal("圆周率是3.14。", result);
    }

    [Fact]
    public void Process_CollapsesRepeatedPunctuation()
    {
        Assert.Equal("真的吗？", SpeechPostProcessor.Process("真的吗???", isFinal: true));
        Assert.Equal("你好。", SpeechPostProcessor.Process("你好。。。。", isFinal: true));
    }

    [Fact]
    public void Process_RemovesAdjacentDuplicateWords()
    {
        var result = SpeechPostProcessor.Process("我们 我们 去吃饭", isFinal: true);

        Assert.Equal("我们去吃饭。", result);
    }

    [Fact]
    public void Process_KeepsIntentionalRepeatedCharacterWords()
    {
        // 「看看」「谢谢」本身是合法叠词，不应被当成口误删掉。
        Assert.Equal("看看。", SpeechPostProcessor.Process("看看", isFinal: true));
        Assert.Equal("谢谢你。", SpeechPostProcessor.Process("谢谢 谢谢 你", isFinal: true));
    }

    [Fact]
    public void Process_AddsSpacesAroundEmbeddedEnglishWords()
    {
        var result = SpeechPostProcessor.Process("我用Python写代码", isFinal: true);

        Assert.Equal("我用 Python 写代码。", result);
    }

    [Fact]
    public void Process_DoesNotAddSpaceBetweenChineseAndDigits()
    {
        var result = SpeechPostProcessor.Process("我有3个苹果", isFinal: true);

        Assert.Equal("我有3个苹果。", result);
    }

    [Fact]
    public void Process_DoesNotAppendPunctuationForPartialResults()
    {
        var result = SpeechPostProcessor.Process("今天天气不错", isFinal: false);

        Assert.Equal("今天天气不错", result);
    }

    [Fact]
    public void Process_ReplacesTrailingClausePunctuationWithFullStop()
    {
        Assert.Equal("你好。", SpeechPostProcessor.Process("你好，", isFinal: true));
    }

    [Fact]
    public void Process_KeepsExistingTerminalPunctuationBeforeClosingQuote()
    {
        var result = SpeechPostProcessor.Process("他说“好。”", isFinal: true);

        Assert.Equal("他说“好。”", result);
    }

    [Fact]
    public void Process_ConvertsAsciiQuotesInChineseContext()
    {
        var result = SpeechPostProcessor.Process("他说\"你好\"", isFinal: true);

        Assert.Equal("他说“你好”。", result);
    }

    [Fact]
    public void Process_LeavesPureEnglishTextAlone()
    {
        Assert.Equal("Hello world.", SpeechPostProcessor.Process("Hello world.", isFinal: true));
        Assert.Equal("don't stop", SpeechPostProcessor.Process("don't stop", isFinal: true));
    }

    [Fact]
    public void Process_NormalizesFullWidthLettersAndSpaces()
    {
        var result = SpeechPostProcessor.Process("Ｈｅｌｌｏ　ｗｏｒｌｄ", isFinal: true);

        Assert.Equal("Hello world", result);
    }

    [Fact]
    public void Process_StripsLeadingPunctuationInChineseText()
    {
        var result = SpeechPostProcessor.Process("   ，你好", isFinal: true);

        Assert.Equal("你好。", result);
    }

    [Fact]
    public void Process_KeepsApostropheInsideEnglishWordInMixedText()
    {
        var result = SpeechPostProcessor.Process("don't 很好", isFinal: true);

        Assert.Equal("don't 很好。", result);
    }

    [Fact]
    public void Process_IsIdempotentForFinalResults()
    {
        var once = SpeechPostProcessor.Process("我们 我们 去吃饭,好吗", isFinal: true);
        var twice = SpeechPostProcessor.Process(once, isFinal: true);

        Assert.Equal("我们去吃饭，好吗。", once);
        Assert.Equal(once, twice);
    }

    [Fact]
    public void Process_CanDisableTerminalPunctuation()
    {
        var options = new SpeechPostProcessOptions { AppendTerminalPunctuation = false };

        Assert.Equal("你好", SpeechPostProcessor.Process("你好", isFinal: true, options));
    }

    [Fact]
    public void Process_CanDisableDuplicateRemoval()
    {
        var options = new SpeechPostProcessOptions { RemoveDuplicateWords = false };

        var result = SpeechPostProcessor.Process("我们 我们 去", isFinal: true, options);

        Assert.Equal("我们我们去。", result);
    }

    [Fact]
    public void Process_ConvertsEllipsis()
    {
        Assert.Equal("我想想……", SpeechPostProcessor.Process("我想想...", isFinal: true));
    }
}
