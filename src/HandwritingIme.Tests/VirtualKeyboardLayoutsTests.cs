using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class VirtualKeyboardLayoutsTests
{
    /// <summary>某一行真正占用的横向权重：包含从上面跨下来的跨行键。</summary>
    private static double EffectiveRowUnits(VirtualKeyboardPage page, int row)
    {
        var total = 0d;
        for (var i = 0; i <= row; i++)
        {
            foreach (var key in page.Rows[i].Keys)
            {
                if (i + Math.Max(1, key.RowSpan) > row)
                {
                    total += Math.Max(1, key.Weight);
                }
            }

            if (i == row && page.Rows[i].Indent > 0)
            {
                total += page.Rows[i].Indent * VirtualKeyboardLayouts.UnitWeight;
            }
        }

        return total;
    }

    private static IEnumerable<VirtualKeyboardKey> AllKeys(VirtualKeyboardPage page)
        => page.Rows.SelectMany(row => row.Keys);

    [Fact]
    public void Letters_HasFourReferenceRowsWithoutDigitRow()
    {
        var page = VirtualKeyboardLayouts.BuildLetters();

        // 参考图的 26 键面只有 4 行：没有数字行，数字走独立的「数字」面板。
        Assert.Equal(VirtualKeyboardLayout.Letters, page.Layout);
        Assert.Equal(4, page.Rows.Count);

        var letters = AllKeys(page).Where(key => key.Action == KeyboardKeyAction.Letter).ToArray();
        Assert.Equal(26, letters.Length);
        Assert.Equal("qwertyuiop", string.Concat(page.Rows[0].Keys.Select(key => key.Label)));

        Assert.DoesNotContain(AllKeys(page), key => key.Action == KeyboardKeyAction.Digit);
        Assert.Contains(
            AllKeys(VirtualKeyboardLayouts.BuildNumbers()),
            key => key.Action == KeyboardKeyAction.Digit);

        Assert.Contains(AllKeys(page), key => key.Action == KeyboardKeyAction.Backspace);
        Assert.Contains(AllKeys(page), key => key.Action == KeyboardKeyAction.Space);
        Assert.Contains(AllKeys(page), key => key.Action == KeyboardKeyAction.Enter);
        Assert.Contains(AllKeys(page), key => key.Action == KeyboardKeyAction.SwitchLanguage);
    }
    [Fact]
    public void Letters_ShiftOnlyChangesLabels()
    {
        var lower = VirtualKeyboardLayouts.BuildLetters(shift: false);
        var upper = VirtualKeyboardLayouts.BuildLetters(shift: true);

        var lowerKeys = lower.Rows[0].Keys;
        var upperKeys = upper.Rows[0].Keys;

        Assert.Equal("q", lowerKeys[0].Label);
        Assert.Equal("Q", upperKeys[0].Label);
        Assert.Equal(lowerKeys[0].VirtualKey, upperKeys[0].VirtualKey);
    }
    [Fact]
    public void Letters_EnglishModeUsesWordModeToggle()
    {
        var pinyin = VirtualKeyboardLayouts.BuildLetters();
        var direct = VirtualKeyboardLayouts.BuildLetters(englishWordMode: false);
        var word = VirtualKeyboardLayouts.BuildLetters(englishWordMode: true);

        Assert.Contains(AllKeys(pinyin), key => key.Label == "分词" && key.Action == KeyboardKeyAction.Segment);
        // 英文直上屏面：功能键改为「小写 / 大写」切换键（原「字母」）。
        Assert.Contains(AllKeys(direct), key => key.Label == "小写" && key.Action == KeyboardKeyAction.WordModeToggle);
        Assert.Contains(AllKeys(word), key => key.Label == "单词" && key.Action == KeyboardKeyAction.WordModeToggle);
        Assert.DoesNotContain(AllKeys(direct), key => key.Action == KeyboardKeyAction.Segment);
        Assert.DoesNotContain(AllKeys(word), key => key.Action == KeyboardKeyAction.Segment);
    }

    [Fact]
    public void Letters_EnglishUpperCase_ShowsUppercaseKeycaps()
    {
        var lower = VirtualKeyboardLayouts.BuildLetters(englishWordMode: false, englishUpper: false);
        var upper = VirtualKeyboardLayouts.BuildLetters(englishWordMode: false, englishUpper: true);

        Assert.Contains(AllKeys(lower), key => key.Label == "q" && key.Action == KeyboardKeyAction.Letter);
        Assert.Contains(AllKeys(lower), key => key.Label == "小写" && key.Action == KeyboardKeyAction.WordModeToggle);
        Assert.Contains(AllKeys(upper), key => key.Label == "Q" && key.Action == KeyboardKeyAction.Letter);
        Assert.Contains(AllKeys(upper), key => key.Label == "大写" && key.Action == KeyboardKeyAction.WordModeToggle);
        // 虚拟键码不随大小写变化（上屏大小写由 shift 参数决定）。
        var lowerQ = AllKeys(lower).First(k => k.Label == "q");
        var upperQ = AllKeys(upper).First(k => k.Label == "Q");
        Assert.Equal(lowerQ.VirtualKey, upperQ.VirtualKey);
    }

    [Fact]
    public void Symbols_EnglishMode_UsesEnglishCommonSymbols()
    {
        var chinese = VirtualKeyboardLayouts.BuildSymbols(0, 0);
        var english = VirtualKeyboardLayouts.BuildSymbols(0, 0, english: true);

        var chineseLabels = chinese.Rows.SelectMany(r => r.Keys).Select(k => k.Label).ToArray();
        var englishLabels = english.Rows.SelectMany(r => r.Keys).Select(k => k.Label).ToArray();

        // 中文常用符号首页以全角标点开头；英文模式应为半角西文标点。
        Assert.Contains("，", chineseLabels);
        Assert.DoesNotContain("，", englishLabels);
        Assert.Contains(".", englishLabels);
        Assert.Contains(",", englishLabels);
        Assert.Contains("?", englishLabels);
    }

    [Fact]
    public void Numbers_HasDigitPadAndRequiredKeys()
    {
        var page = VirtualKeyboardLayouts.BuildNumbers();
        var keys = AllKeys(page).ToArray();

        // 参考图：4 行 × 5 列——竖排运算符 + 3 列数字 + 右功能列。
        Assert.Equal(4, page.Rows.Count);
        Assert.Equal(
            new[] { '0', '1', '2', '3', '4', '5', '6', '7', '8', '9' },
            keys.Where(key => key.Action == KeyboardKeyAction.Digit).Select(key => key.Label[0]).OrderBy(c => c));

        // 前三行的 1..9 与右列 0 / "." 都不走候选，直接上屏。
        Assert.Equal(new[] { '1', '2', '3' }, page.Rows[0].Keys.Skip(1).Take(3).Select(k => k.Label[0]));
        Assert.Equal("0", page.Rows[1].Keys[^1].Label);
        Assert.Contains(keys, key => key.Action == KeyboardKeyAction.Text && key.Text == ".");
        Assert.All(
            keys.Where(key => key.Action == KeyboardKeyAction.Digit),
            key => Assert.Equal(0x30 + (key.Label[0] - '0'), key.VirtualKey));
        Assert.Equal(
            0xBE,
            Assert.Single(keys, key => key.Action == KeyboardKeyAction.Text && key.Text == ".").VirtualKey);
        Assert.Contains(keys, key => key.Action == KeyboardKeyAction.Backspace);
        Assert.Contains(keys, key => key.Action == KeyboardKeyAction.Enter);

        // 最左列跨前三行堆 + - × /，四个运算符都可点。
        var operators = Assert.Single(page.Rows[0].Keys, key => key.IsStack);
        Assert.Equal(3, operators.RowSpan);
        Assert.Equal(new[] { "+", "-", "×", "/" }, operators.Stack!.Select(key => key.Label));

        var bottom = page.Rows[^1].Keys;
        Assert.Equal(
            new[] { "符号", "^_^", "空格", "返回", "回车" },
            bottom.Select(key => key.Label));
        Assert.Equal(KeyboardKeyAction.SwitchLayout, bottom[1].Action);
        Assert.Equal("Emoji", bottom[1].Text);
        Assert.Equal(KeyboardKeyAction.Space, bottom[2].Action);
        Assert.Equal("Return", bottom[3].Text);
        Assert.Equal(KeyboardKeyAction.Enter, bottom[4].Action);

        // 回车不再跨行，位于底行最右（参考图的箭头键）。
        var enter = Assert.Single(keys, key => key.Action == KeyboardKeyAction.Enter);
        Assert.Equal(1, enter.RowSpan);
    }
    [Fact]
    public void NineKey_ShowsLetterGroupsAndKeepsDigitCodes()
    {
        var page = VirtualKeyboardLayouts.BuildNineKey();
        var keys = page.Rows.SelectMany(row => row.Keys).ToArray();

        // 键面显示 ABC…WXYZ，编码仍是 2..9（复用现有 T9 管线）。
        Assert.Equal(
            new[] { "ABC", "DEF", "GHI", "JKL", "MNO", "PQRS", "TUV", "WXYZ" },
            keys.Where(key => key.Action == KeyboardKeyAction.Digit).Select(key => key.Label));
        Assert.Equal(
            new[] { 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39 },
            keys.Where(key => key.Action == KeyboardKeyAction.Digit).Select(key => key.VirtualKey));

        // 参考图底行是「空格」而不是 0。
        var space = Assert.Single(keys, key => key.Action == KeyboardKeyAction.Space);
        Assert.Equal("空格", space.Label);
    }
    [Fact]
    public void Symbols_HaveSiteCategories()
    {
        // 分类沿用站点分类并删去用户指定的 11 类，共 14 类。
        Assert.Equal(14, VirtualKeyboardLayouts.SymbolPageCount);

        for (var category = 0; category < VirtualKeyboardLayouts.SymbolPageCount; category++)
        {
            var layout = VirtualKeyboardLayouts.BuildSymbols(category);

            Assert.Equal(VirtualKeyboardLayout.Symbols, layout.Layout);
            // 4 行分页：一页 24 符号 + 1 行功能键 = 5 行，PageIndicator 为 "1/N"。
            Assert.Equal($"1/{VirtualKeyboardLayouts.SymbolPageCountOf(category)}", layout.PageIndicator);
            Assert.Equal(5, layout.Rows.Count);
            Assert.Contains(AllKeys(layout), key => key.Action == KeyboardKeyAction.PagePrevious);
            Assert.Contains(AllKeys(layout), key => key.Action == KeyboardKeyAction.PageNext);
            Assert.Contains(AllKeys(layout), key => key.Action == KeyboardKeyAction.Text);
        }
    }

    [Fact]
    public void Symbols_PageIndexIsClamped()
    {
        Assert.Equal(
            VirtualKeyboardLayouts.BuildSymbols(0).Title,
            VirtualKeyboardLayouts.BuildSymbols(-5).Title);
        Assert.Equal(
            VirtualKeyboardLayouts.BuildSymbols(VirtualKeyboardLayouts.SymbolPageCount - 1).Title,
            VirtualKeyboardLayouts.BuildSymbols(99).Title);
    }

    [Fact]
    public void Symbols_SubPagesStayInsideCurrentCategory()
    {
        // 4 行分页：◀▶ 一次翻一页（4 行），分类不变。
        const int category = 7;
        var first = VirtualKeyboardLayouts.BuildSymbols(category, 0);
        var second = VirtualKeyboardLayouts.BuildSymbols(category, 1);
        var pages = VirtualKeyboardLayouts.SymbolPageCountOf(category);

        Assert.True(pages > 2);
        Assert.Equal(first.Title, second.Title);
        Assert.Equal($"1/{pages}", first.PageIndicator);
        Assert.Equal($"2/{pages}", second.PageIndicator);
        // 相邻两页符号内容不同（翻页生效）。
        Assert.NotEqual(
            AllKeys(first).Where(key => key.Action == KeyboardKeyAction.Text).Select(key => key.Label),
            AllKeys(second).Where(key => key.Action == KeyboardKeyAction.Text).Select(key => key.Label));
        // 每页恰好 24 格、符号键（含占位）都是 4 行 × 6 列。
        Assert.Equal(24, AllKeys(first).Count(key => key.Action == KeyboardKeyAction.Text || key.Action == KeyboardKeyAction.Spacer));

        // 子页越界被夹住，分类不受影响。
        Assert.Equal(first.Title, VirtualKeyboardLayouts.BuildSymbols(category, -5).Title);
        Assert.Equal(first.PageIndicator, VirtualKeyboardLayouts.BuildSymbols(category, -5).PageIndicator);
        Assert.Equal($"{pages}/{pages}", VirtualKeyboardLayouts.BuildSymbols(category, 99).PageIndicator);
    }

    [Fact]
    public void Symbols_CoverSiteCategories()
    {
        // 当前保留 14 类，每页 24 个（4×6）。
        var titles = Enumerable.Range(0, VirtualKeyboardLayouts.SymbolPageCount)
            .Select(page => VirtualKeyboardLayouts.BuildSymbols(page).Title)
            .ToArray();
        Assert.Equal(
            new[]
            {
                "常用符号", "数学符号", "数字符号", "上标下标", "图形符号", "箭头符号", "货币符号",
                "英文字母", "圆圈中文字符", "单位符号", "汉语拼音", "表情符号", "交通工具", "变音符号",
            },
            titles);

        for (var category = 0; category < VirtualKeyboardLayouts.SymbolPageCount; category++)
        {
            for (var page = 0; page < VirtualKeyboardLayouts.SymbolPageCountOf(category); page++)
            {
                var symbols = VirtualKeyboardLayouts.SymbolsOf(category, page);
                Assert.Equal(24, symbols.Count);
                Assert.Contains(symbols, symbol => !string.IsNullOrEmpty(symbol));
            }
        }

        // 各类代表符号落在自己的分类里。
        Assert.Contains("，", VirtualKeyboardLayouts.SymbolsOf(0));
        Assert.Contains("∑", VirtualKeyboardLayouts.SymbolsOf(1));
        Assert.Contains("￥", VirtualKeyboardLayouts.SymbolsOf(6));
        Assert.Contains("▲", VirtualKeyboardLayouts.SymbolsOf(4));

        // 全量补录：总量超过 2000 个符号，且不含埃及象形文字。
        var all = Enumerable.Range(0, VirtualKeyboardLayouts.SymbolPageCount)
            .SelectMany(category => Enumerable.Range(0, VirtualKeyboardLayouts.SymbolPageCountOf(category))
                .SelectMany(page => VirtualKeyboardLayouts.SymbolsOf(category, page)))
            .Where(symbol => !string.IsNullOrEmpty(symbol))
            .ToArray();
        Assert.True(all.Length > 2000);
        Assert.DoesNotContain(all, symbol => symbol is "𓀀" or "𓁐" or "𓃀");
    }

    [Theory]
    [InlineData(KeyboardKeySize.Small)]
    [InlineData(KeyboardKeySize.Medium)]
    [InlineData(KeyboardKeySize.Large)]
    [InlineData(KeyboardKeySize.ExtraLarge)]
    public void AdaptiveKeySize_AlwaysStaysInsideTouchTargetBand(KeyboardKeySize size)
    {
        // 从很窄到很宽扫一遍：键高必须夹在 40..76，既不会缩到点不准，也不会在超大屏上变成巨键。
        var page = VirtualKeyboardLayouts.BuildLetters();

        foreach (var width in new double[] { 320, 400, 480, 560, 720, 800, 980, 1400 })
        {
            var metrics = VirtualKeyboardLayouts.Measure(page, width, size);
            Assert.InRange(
                metrics.KeySize,
                VirtualKeyboardLayouts.MinimumKeySize,
                VirtualKeyboardLayouts.MaximumKeySize);
        }
    }

    [Fact]
    public void AdaptiveKeySize_GrowsWithPanelWidthThenClamps()
    {
        var page = VirtualKeyboardLayouts.BuildLetters();

        // 键高随面板宽度等比增长，40 起步、76 封顶。
        Assert.Equal(40, VirtualKeyboardLayouts.Measure(page, 320).KeySize);
        Assert.Equal(55.2, VirtualKeyboardLayouts.Measure(page, 800).KeySize, 1);
        Assert.Equal(76, VirtualKeyboardLayouts.Measure(page, 1400).KeySize);

        // 宽度不同、键宽不同，但都严格等于可用宽度。
        var narrow = VirtualKeyboardLayouts.Measure(page, 480);
        var wide = VirtualKeyboardLayouts.Measure(page, 800);
        Assert.True(wide.Unit > narrow.Unit);
    }
    [Fact]
    public void AdaptiveKeySize_IsIndependentOfFaceColumnCount()
    {
        // 键高按“10 列基准”算，与各面实际列数无关；行数不同只影响面板高度，不影响键高。
        var pages = new[]
        {
            VirtualKeyboardLayouts.BuildLetters(),
            VirtualKeyboardLayouts.BuildNineKey(),
            VirtualKeyboardLayouts.BuildNumbers(),
            VirtualKeyboardLayouts.BuildStrokes(),
            VirtualKeyboardLayouts.BuildSymbols(0),
        };

        foreach (var size in NmCompat.GetValues<KeyboardKeySize>())
        {
            var expected = VirtualKeyboardLayouts.Measure(pages[0], 560, size).KeySize;
            Assert.All(pages, page => Assert.Equal(expected, VirtualKeyboardLayouts.Measure(page, 560, size).KeySize));
        }
    }
    [Fact]
    public void Measure_FitsExactlyInsideThePanelWithoutScrolling()
    {
        // 不再有横向滚动兜底：内容宽度恒等于可用宽度，任何面板宽度都整块缩进去。
        foreach (var width in new double[] { 400, 480, 560, 800, 1200 })
        {
            var page = VirtualKeyboardLayouts.BuildLetters();
            var metrics = VirtualKeyboardLayouts.Measure(page, width);

            Assert.Equal(width - (metrics.Padding * 2), metrics.ContentWidth, 3);
            Assert.True(metrics.ContentWidth <= width);
            Assert.False(VirtualKeyboardLayouts.Measure(page, width, KeyboardKeySize.Small).ContentWidth > width);
        }
    }

    [Fact]
    public void Measure_ScalesKeyHeightAndFontWithPanelWidth()
    {
        var page = VirtualKeyboardLayouts.BuildLetters();

        var narrow = VirtualKeyboardLayouts.Measure(page, 480);
        var normal = VirtualKeyboardLayouts.Measure(page, 560);
        var wide = VirtualKeyboardLayouts.Measure(page, 800);

        Assert.True(narrow.KeySize <= normal.KeySize);
        Assert.True(normal.KeySize < wide.KeySize);
        Assert.True(VirtualKeyboardLayouts.LabelFontSize(narrow.KeySize)
            <= VirtualKeyboardLayouts.LabelFontSize(wide.KeySize));

        // 键高 = 面板宽 × 0.069 × 档位，夹在 40..76。
        Assert.Equal(55.2, wide.KeySize, 1);
        Assert.Equal(40, narrow.KeySize, 1);
    }
    [Fact]
    public void PanelHeight_AccountsForRowsAndKeySize()
    {
        var page = VirtualKeyboardLayouts.BuildLetters();

        var small = VirtualKeyboardLayouts.PanelHeight(page, 560, KeyboardKeySize.Small);
        var large = VirtualKeyboardLayouts.PanelHeight(page, 560, KeyboardKeySize.Large);

        Assert.True(small >= page.Rows.Count * VirtualKeyboardLayouts.MinimumTouchTarget);
        Assert.True(large > small);
    }

    [Fact]
    public void Letters_MiddleRowIsHalfKeyStaggeredLikeReference()
    {
        var page = VirtualKeyboardLayouts.BuildLetters();

        // 参考图（800 DIP）：Q 行不动；A 行右移 1/2 键宽、行尾留 1/2 键宽空档；
        // Z 行最左是 1.5 键宽的 Shift（参考图「分词」位），因此整行不再右移。
        Assert.Equal(0, page.Rows[0].Indent);
        Assert.Equal(0.5, page.Rows[1].Indent);
        Assert.Equal(0, page.Rows[2].Indent);
        Assert.Equal(0, page.Rows[3].Indent);

        Assert.Equal(9, page.Rows[1].Keys.Count);
        Assert.Equal(
            VirtualKeyboardLayouts.PageUnits(page) - (VirtualKeyboardLayouts.UnitWeight / 2),
            VirtualKeyboardLayouts.RowUnits(page.Rows[1]));
    }
    [Fact]
    public void Letters_BottomRowMatchesReferenceKeyOrderAndWidths()
    {
        var page = VirtualKeyboardLayouts.BuildLetters();
        var bottom = page.Rows[^1];

        // 参考图底行：符号 · 中文·英 · ，· 空格 · 。· .!12 · 回车，合计正好 10 个键宽。
        Assert.Equal(
            new[] { "符号", "中文·英", "，", "空格", "。", ".!12", "回车" },
            bottom.Keys.Select(key => key.Label));
        Assert.Equal(
            new[]
            {
                VirtualKeyboardLayouts.FunctionKeyWeight,
                VirtualKeyboardLayouts.FunctionKeyWeight,
                VirtualKeyboardLayouts.UnitWeight,
                VirtualKeyboardLayouts.SpaceKeyWeight,
                VirtualKeyboardLayouts.UnitWeight,
                VirtualKeyboardLayouts.FunctionKeyWeight,
                VirtualKeyboardLayouts.FunctionKeyWeight,
            },
            bottom.Keys.Select(key => key.Weight));
        Assert.Equal(VirtualKeyboardLayouts.UnitWeight * 10, VirtualKeyboardLayouts.RowUnits(bottom));

        // 空格只有 2 键宽（参考图比例），不再是旧版的 4.5 键宽。
        Assert.Equal(20, VirtualKeyboardLayouts.SpaceKeyWeight);
    }

    [Fact]
    public void Letters_BackspaceAndEnterSitOnTheRightEdgeOfTheirRows()
    {
        var page = VirtualKeyboardLayouts.BuildLetters();

        // 参考图：退格在 Z 行最右，回车在底行最右，两者都是 1.5 键宽。
        var backspace = page.Rows[2].Keys[^1];
        Assert.Equal(KeyboardKeyAction.Backspace, backspace.Action);
        Assert.Equal(VirtualKeyboardLayouts.FunctionKeyWeight, backspace.Weight);

        var enter = page.Rows[3].Keys[^1];
        Assert.Equal(KeyboardKeyAction.Enter, enter.Action);
        Assert.Equal(VirtualKeyboardLayouts.FunctionKeyWeight, enter.Weight);
    }
    [Fact]
    public void Letters_AllLetterKeysKeepStandardWidth()
    {
        var letters = AllKeys(VirtualKeyboardLayouts.BuildLetters())
            .Where(key => key.Action == KeyboardKeyAction.Letter)
            .ToArray();

        // 列宽一致：字母键既不加宽也不压缩，错位由整行的 Indent 负责。
        Assert.All(letters, key => Assert.Equal(VirtualKeyboardLayouts.UnitWeight, key.Weight));
    }

    [Fact]
    public void Letters_FunctionKeysAreWeightedByVisualImportance()
    {
        var page = VirtualKeyboardLayouts.BuildLetters();
        var keys = AllKeys(page).ToArray();

        var space = Assert.Single(keys, key => key.Action == KeyboardKeyAction.Space);
        // 三排左侧的「分词」键：拼音有编码时插入音节分隔符，其余场景回退为 Shift。
        var segment = Assert.Single(keys, key => key.Action == KeyboardKeyAction.Segment);
        var backspace = Assert.Single(keys, key => key.Action == KeyboardKeyAction.Backspace);
        var enter = Assert.Single(keys, key => key.Action == KeyboardKeyAction.Enter);
        var language = Assert.Single(keys, key => key.Action == KeyboardKeyAction.SwitchLanguage);

        Assert.Equal(VirtualKeyboardLayouts.SpaceKeyWeight, space.Weight);
        Assert.Equal(VirtualKeyboardLayouts.FunctionKeyWeight, segment.Weight);
        Assert.Equal(VirtualKeyboardLayouts.FunctionKeyWeight, backspace.Weight);
        Assert.Equal(VirtualKeyboardLayouts.FunctionKeyWeight, enter.Weight);
        Assert.Equal(VirtualKeyboardLayouts.FunctionKeyWeight, language.Weight);

        // 底行不是等宽：空格明显最宽，其余键（含标点）都比它窄。
        Assert.All(page.Rows[^1].Keys.Where(key => key.Action != KeyboardKeyAction.Space),
            key => Assert.True(key.Weight < space.Weight));
    }

    [Fact]
    public void Strokes_FollowTheReferenceFourRowSixColumnLayout()
    {
        var page = VirtualKeyboardLayouts.BuildStrokes();
        var units = VirtualKeyboardLayouts.PageUnits(page);

        // 参考图列宽：竖排标点 30 / 一 35 / 丨 27 / 丿 26 / 空档 20 / 功能列 28。
        Assert.Equal(166, units);
        Assert.Equal(4, page.Rows.Count);

        var letterRow = page.Rows[0].Keys;
        Assert.True(letterRow[0].IsStack);
        Assert.Equal(3, letterRow[0].RowSpan);
        Assert.Equal(new[] { 30, 35, 27, 26, 20, 28 }, letterRow.Select(key => key.Weight));
        Assert.Equal(KeyboardKeyAction.Spacer, letterRow[4].Action);

        // 底行是 符号 · 中文·英 · 空格 · .!12 · 空档 · 回车。
        Assert.Equal(
            new[] { "符号", "中文·英", "空格", ".!12", string.Empty, "回车" },
            page.Rows[3].Keys.Select(key => key.Label));
    }

    [Fact]
    public void Strokes_GroupWordIsAOneShotSeparatorNotEnter()
    {
        var keys = VirtualKeyboardLayouts.BuildStrokes().Rows.SelectMany(row => row.Keys).ToArray();

        // 多文输入法的「词组/组词」是一次性分隔键：不能接到回车上，否则按下就直接上屏首选。
        var groupWord = Assert.Single(keys, key => key.Label == "组词");
        Assert.Equal(KeyboardKeyAction.GroupWord, groupWord.Action);
        Assert.True(groupWord.ShowLabelText);

        // 真正的回车仍在底行最右。
        var enter = Assert.Single(keys, key => key.Action == KeyboardKeyAction.Enter);
        Assert.Equal("回车", enter.Label);
    }
    [Fact]
    public void Symbols_FunctionRowSharesGridColumnWeights()
    {
        for (var category = 0; category < VirtualKeyboardLayouts.SymbolPageCount; category++)
        {
            var rows = VirtualKeyboardLayouts.BuildSymbols(category).Rows;
            var gridWeights = rows[0].Keys.Select(key => key.Weight).ToArray();

            // 4 行分页：每行 6 列标准键宽，列线严格对齐。
            Assert.Equal(6, gridWeights.Length);
            Assert.All(gridWeights, weight => Assert.Equal(VirtualKeyboardLayouts.UnitWeight, weight));

            // 4 行符号行权重一致；末行不足 6 个用 Spacer(10)（=标准键宽）补齐，列线仍对齐。
            var symbolRows = rows.Take(rows.Count - 1).ToArray();
            Assert.True(symbolRows.Length > 0);
            foreach (var row in symbolRows)
            {
                Assert.Equal(gridWeights, row.Keys.Select(key => key.Weight).ToArray());
            }

            // 功能键行与网格同列宽。
            Assert.Equal(gridWeights, rows[^1].Keys.Select(key => key.Weight).ToArray());
        }
    }

    [Fact]
    public void FourRowFaces_FillTheirReferenceGridOnEveryRow()
    {
        // 26 键 / 9 键 / 数字 / 笔画：每行（含竖排小格与占位）都铺满本面宽度。
        foreach (var page in new[]
                 {
                     VirtualKeyboardLayouts.BuildLetters(),
                     VirtualKeyboardLayouts.BuildNineKey(),
                     VirtualKeyboardLayouts.BuildNumbers(),
                     VirtualKeyboardLayouts.BuildStrokes(),
                 })
        {
            var units = VirtualKeyboardLayouts.PageUnits(page);
            for (var row = 0; row < page.Rows.Count; row++)
            {
                // A 行按参考图右移 1/2 键宽、行尾留 1/2 空档，因此有效占位比整页少 5。
                var expected = page.Rows[row].Indent > 0 ? units - (page.Rows[row].Indent * 10) : units;
                Assert.Equal(expected, EffectiveRowUnits(page, row));
            }
        }

        var symbols = VirtualKeyboardLayouts.BuildSymbols(0);
        var symbolUnits = VirtualKeyboardLayouts.PageUnits(symbols);
        for (var row = 0; row < symbols.Rows.Count; row++)
        {
            Assert.Equal(symbolUnits, EffectiveRowUnits(symbols, row));
        }
    }
    [Fact]
    public void Letters_PageUnitsCoverEveryRowIncludingIndent()
    {
        var page = VirtualKeyboardLayouts.BuildLetters();
        var pageUnits = VirtualKeyboardLayouts.PageUnits(page);

        // 参考图 4 行：Q 行 / Z 行 / 底行都是整 10 键宽，A 行右移 1/2 键宽后留 1/2 键宽空档。
        Assert.Equal(VirtualKeyboardLayouts.UnitWeight * 10, pageUnits);
        Assert.Equal(pageUnits, VirtualKeyboardLayouts.RowUnits(page.Rows[0]));
        Assert.Equal(pageUnits, VirtualKeyboardLayouts.RowUnits(page.Rows[2]));
        Assert.Equal(pageUnits, VirtualKeyboardLayouts.RowUnits(page.Rows[3]));
        Assert.Equal(pageUnits - (VirtualKeyboardLayouts.UnitWeight / 2), VirtualKeyboardLayouts.RowUnits(page.Rows[1]));
    }
    [Fact]
    public void KeyPaddingAndFontScaleWithKeyHeightAndStayInsideTheKey()
    {
        var sizes = new double[] { 40, 46, 54, 62, 76 };

        for (var index = 1; index < sizes.Length; index++)
        {
            Assert.True(
                VirtualKeyboardLayouts.LabelFontSize(sizes[index - 1])
                < VirtualKeyboardLayouts.LabelFontSize(sizes[index]));
        }

        foreach (var size in sizes)
        {
            var padding = VirtualKeyboardLayouts.KeyPadding(size);
            Assert.True(padding > 0);
            Assert.True(padding * 2 < size);
            Assert.True(VirtualKeyboardLayouts.SecondaryFontSize(size) < VirtualKeyboardLayouts.LabelFontSize(size));
        }
    }

    [Fact]
    public void NineKey_FollowsReferenceFiveColumnPartition()
    {
        var page = VirtualKeyboardLayouts.BuildNineKey();

        // 参考图第 14 张：4 行 × 5 列（竖排标点 / 3 列字母组 / 功能列），列宽 30 / 35 / 36 / 34 / 23。
        Assert.Equal(4, page.Rows.Count);
        // 第 1 行有竖排标点列（跨 3 行），其余行只有 4 个键。
        Assert.Equal(5, page.Rows[0].Keys.Count);
        Assert.Equal(4, page.Rows[1].Keys.Count);
        Assert.Equal(4, page.Rows[2].Keys.Count);
        Assert.Equal(5, page.Rows[3].Keys.Count);
        Assert.Equal(158, VirtualKeyboardLayouts.PageUnits(page));
        for (var row = 0; row < page.Rows.Count; row++)
        {
            // 竖排标点列跨 3 行：下面几行自身没有这个键，但视觉上仍占满整列。
            Assert.Equal(158, EffectiveRowUnits(page, row));
        }

        Assert.Equal(
            new[] { 30d, 35d, 36d, 34d, 23d },
            page.Rows[0].Keys.Select(key => (double)key.Weight));
        // 第 2、3 行是 35 / 36 / 34 / 23；底行左端换成 30 的「符号」。
        Assert.All(
            page.Rows.Skip(1).Take(2),
            row => Assert.Equal(new[] { 35d, 36d, 34d, 23d }, row.Keys.Select(key => (double)key.Weight)));
        Assert.Equal(
            new[] { 30d, 35d, 36d, 34d, 23d },
            page.Rows[3].Keys.Select(key => (double)key.Weight));

        // 左列是竖排标点，底行左起是 符号 / 中·英 / 空格 / ，.!12 / 回车。
        Assert.True(page.Rows[0].Keys[0].IsStack);
        Assert.Equal(
            new[] { "符号", "中·英", "空格", "，.!12", "回车" },
            page.Rows[3].Keys.Select(key => key.Label));

        // 九宫格这一格按用户确认改回中英切换，不是返回键。
        var language = page.Rows[3].Keys[1];
        Assert.Equal(KeyboardKeyAction.SwitchLanguage, language.Action);
    }

    [Fact]
    public void Measure_WithTargetHeight_TightensMarginsAndFillsPanel()
    {
        // 贴合面板时：按键变高、上下留白对称收窄、左右略收、面板总高不变。
        // 末排下方不再比上方多出一块空白，两侧按键也更贴近外框。
        var page = VirtualKeyboardLayouts.BuildStrokes();
        const double panelWidth = 618;   // 640 面板扣掉外框后的可用宽度
        const double target = 242;       // 380 面板的内容区高度

        var metrics = VirtualKeyboardLayouts.Measure(page, panelWidth, KeyboardKeySize.Medium, target);
        var plain = VirtualKeyboardLayouts.Measure(page, panelWidth, KeyboardKeySize.Medium);

        // 上下留白都收窄（键盘框整体高度不变，省下的空间让给按键）。
        Assert.True(metrics.TopPadding < plain.Padding);
        // 顶部 padding 比底部多 2 DIP：抵消键帽 3 DIP 底边阴影预留，
        // 视觉上 4 / 下 5、下方恰大 1px（用户确认的容差）。
        Assert.True(metrics.TopPadding - metrics.BottomPadding == 2,
            $"top={metrics.TopPadding} bottom={metrics.BottomPadding}");
        Assert.Equal(2, metrics.BottomPadding);
        // 左右留白略收（仍保留边框空间，不像贴图皮肤那样压到 1px）。
        Assert.True(metrics.Padding < plain.Padding, $"side={metrics.Padding} plain={plain.Padding}");
        Assert.True(metrics.Padding >= 4);
        // 行距收紧，省下的高度全部给按键——按键比对称几何更高。
        Assert.True(metrics.Gap <= plain.Gap);
        Assert.True(metrics.KeySize > plain.KeySize,
            $"fitted={metrics.KeySize} plain={plain.KeySize}");
        // 面板总高贴合目标（键高四舍五入到 1 位小数，4 行累积误差 ≤0.2 DIP），不撑大窗口。
        Assert.InRange(metrics.PanelHeight, target - 0.3, target + 0.3);
    }

    [Fact]
    public void SecondaryFontSize_NeverBelowTenSoChineseLabelsDoNotSmear()
    {
        // 中文字体在 7~8px 时笔画 hinting 会粘连：「通配」等双字副标签
        // 看起来像上下堆叠。副标签字号必须始终 >= 10px（与主标签同下限），
        // 且在常见键高范围内仍随键高放大。
        foreach (var keyHeight in new double[] { 30, 40, 46, 54, 62, 76, 90 })
        {
            var secondary = VirtualKeyboardLayouts.SecondaryFontSize(keyHeight);
            Assert.True(secondary >= 10,
                $"keyHeight={keyHeight} secondary={secondary}");
        }

        Assert.True(VirtualKeyboardLayouts.SecondaryFontSize(76)
                    > VirtualKeyboardLayouts.SecondaryFontSize(40));
    }
}
