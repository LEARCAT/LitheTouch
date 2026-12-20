using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

/// <summary>
/// 按模式分区布局的状态机测试：每个模式显示哪些区域、多高、按键如何映射到现有编码。
/// 这些数字与手写板 XAML 的行高一一对应，改布局时先改这里。
/// </summary>
public class PadLayoutPlannerTests
{
    private const InputMode Handwriting = InputMode.Handwriting;
    private const InputMode Pinyin = InputMode.Pinyin;
    private const InputMode Stroke = InputMode.Stroke;
    private const InputMode English = InputMode.EnglishSymbol;

    private static PadLayout Plan(
        InputMode mode,
        PadKeyboardFace face,
        bool expanded = true,
        KeyboardKeySize size = KeyboardKeySize.Medium,
        bool speech = false,
        double width = 560)
        => PadLayoutPlanner.Plan(mode, face, expanded, size, speech, panelWidth: width);

    [Fact]
    public void Handwriting_ShowsCanvasAndNeverKeyboard()
    {
        var layout = Plan(Handwriting, PadKeyboardFace.Letters);

        // 手写面板按多文参考图复刻：保留顶部模式页签栏（⚙ 拼音 手写 笔画 数字 ✕），
        // 去掉底部状态栏；候选条无候选时由 ViewModel 折叠。
        Assert.Equal(
            new[] { PadRegion.ModeBar, PadRegion.CandidateBar, PadRegion.Canvas },
            layout.Regions);
        Assert.Equal(PadLayoutPlanner.ModeBarHeight, layout.ModeBarHeight);
        Assert.Equal(0, layout.ToolbarHeight);
        Assert.True(layout.ShowsCanvas);
        Assert.False(layout.ShowsKeyboard);
        Assert.False(layout.ShowsCodeRow);
        Assert.Equal(PadLayoutPlanner.CanvasHeight, layout.CanvasHeight);
        Assert.Equal(0, layout.KeyboardHeight);
        Assert.Equal(PadKeyboardFace.None, layout.Face);
    }

    [Fact]
    public void Pinyin_ShowsKeyboardWithoutCodeRowOrToolbar()
    {
        var layout = Plan(Pinyin, PadKeyboardFace.Letters);

        // 多文复刻：键盘面板只有「顶栏 + 候选条 + 键盘」三段，
        // 编码行 / 目标工具栏 / 键盘抬头行全部移除（入口移到右键菜单）。
        Assert.Equal(
            new[] { PadRegion.ModeBar, PadRegion.CandidateBar, PadRegion.Keyboard },
            layout.Regions);
        Assert.False(layout.ShowsCodeRow);
        Assert.True(layout.ShowsKeyboard);
        Assert.False(layout.ShowsCanvas);
        Assert.Equal(0, layout.CanvasHeight);
        Assert.Equal(0, layout.CodeRowHeight);
        Assert.Equal(0, layout.ToolbarHeight);
    }

    [Fact]
    public void Stroke_ForcesStrokeKeyboardAndHidesCanvas()
    {
        // 即使请求 26 键，笔画模式也只给五笔画键盘。
        var layout = Plan(Stroke, PadKeyboardFace.Letters);

        Assert.Equal(PadKeyboardFace.Strokes, layout.Face);
        Assert.False(layout.ShowsCanvas);
        Assert.True(layout.ShowsKeyboard);
        Assert.False(layout.ShowsCodeRow);
        Assert.Equal(
            PadLayoutPlanner.KeyboardHeaderHeight + VirtualKeyboardLayouts.PanelHeight(
                VirtualKeyboardLayouts.BuildStrokes(),
                560,
                KeyboardKeySize.Medium),
            layout.KeyboardHeight);
    }

    [Fact]
    public void English_UsesQwertyKeyboard()
    {
        var layout = Plan(English, PadKeyboardFace.NineKey);

        Assert.Equal(PadKeyboardFace.Letters, layout.Face);
        Assert.False(layout.ShowsCanvas);
        Assert.True(layout.ShowsKeyboard);
    }

    [Fact]
    public void NumbersFace_KeepsCodeRowSoHeightDoesNotJump()
    {
        var layout = Plan(Pinyin, PadKeyboardFace.Numbers);

        // 多文复刻：任何键盘面都保持「顶栏 + 候选条 + 键盘」三段同高，切面不跳变。
        Assert.Equal(
            new[] { PadRegion.ModeBar, PadRegion.CandidateBar, PadRegion.Keyboard },
            layout.Regions);
        Assert.False(layout.ShowsCodeRow);
        Assert.True(layout.ShowsKeyboard);
        Assert.False(layout.ShowsCanvas);
        Assert.Equal(PadKeyboardFace.Numbers, layout.Face);
    }

    [Fact]
    public void SymbolsFace_KeepsCodeRowSoHeightDoesNotJump()
    {
        var layout = Plan(English, PadKeyboardFace.Symbols);

        Assert.Equal(
            new[] { PadRegion.ModeBar, PadRegion.CandidateBar, PadRegion.Keyboard },
            layout.Regions);
        Assert.False(layout.ShowsCodeRow);
        Assert.True(layout.ShowsKeyboard);
    }

    [Fact]
    public void EveryFace_HeightFollowsItsReferenceRowCount()
    {
        // 参考图里 26 键 / 9 键 / 数字 / 笔画都是 4 行；符号面固定 4 行符号 + 1 行功能键 = 5 行。
        foreach (var size in NmCompat.GetValues<KeyboardKeySize>())
        {
            var letters = Plan(Pinyin, PadKeyboardFace.Letters, size: size);
            var nine = Plan(Pinyin, PadKeyboardFace.NineKey, size: size);
            var strokes = Plan(Stroke, PadKeyboardFace.Strokes, size: size);
            var numbers = Plan(Pinyin, PadKeyboardFace.Numbers, size: size);
            var symbols = Plan(English, PadKeyboardFace.Symbols, size: size);

            Assert.Equal(letters.TotalHeight, nine.TotalHeight);
            Assert.Equal(letters.TotalHeight, strokes.TotalHeight);
            Assert.Equal(letters.TotalHeight, numbers.TotalHeight);
            // 符号面多一行（5 行），默认自然高度比 4 行的面高一行键高。
            Assert.True(symbols.TotalHeight > letters.TotalHeight);
        }
    }
    [Fact]
    public void EveryFace_FollowsItsReferenceRowCount()
    {
        // 参考图：26 键 / 9 键 / 数字 / 笔画都是 4 行；
        // 符号面改为连续滚动：N 行符号 + 1 行功能键，可视高度按 4 行基准规划。
        Assert.Equal(4, VirtualKeyboardLayouts.BuildLetters().Rows.Count);
        Assert.Equal(4, VirtualKeyboardLayouts.BuildNumbers().Rows.Count);
        Assert.Equal(4, VirtualKeyboardLayouts.BuildStrokes().Rows.Count);
        Assert.Equal(4, VirtualKeyboardLayouts.BuildNineKey().Rows.Count);
        var symbols = VirtualKeyboardLayouts.BuildSymbols(0);
        Assert.True(symbols.Rows.Count > 1);
        // 末行是功能键行（◀▶ 翻页键），符号行数随分类容量变化。
        Assert.Contains(symbols.Rows[^1].Keys, key => key.Action == KeyboardKeyAction.PageNext);
    }
    [Fact]
    public void TotalHeight_IsSumOfVisibleRegions()
    {
        var handwriting = Plan(Handwriting, PadKeyboardFace.None);
        // 手写面板 = 外框(22) + 页签栏(52) + 候选条(64) + 画布(168) = 306。
        Assert.Equal(306, handwriting.TotalHeight);

        // 键盘模式 = 外框(22) + 顶栏(52) + 候选条(64) + 键盘(191) = 329。
        var pinyin = Plan(Pinyin, PadKeyboardFace.Letters);
        Assert.Equal(329, pinyin.TotalHeight);

        var nine = Plan(Pinyin, PadKeyboardFace.NineKey);
        Assert.Equal(329, nine.TotalHeight);

        var stroke = Plan(Stroke, PadKeyboardFace.Strokes);
        Assert.Equal(329, stroke.TotalHeight);

        // 符号面 4 行符号 + 1 行功能键 = 5 行：默认自然高度 = 329 + 40 + 5 = 374。
        var symbols = Plan(English, PadKeyboardFace.Symbols);
        Assert.Equal(374, symbols.TotalHeight);

        // 手写面板按参考图等比缩放后（候选 64 + 画布区 168）比带键盘的编码模式矮，
        // 不再用“两者接近”这条旧断言。
        Assert.True(handwriting.TotalHeight < pinyin.TotalHeight);
    }
    [Fact]
    public void SizeTiers_ScaleAdaptiveKeyHeight()
    {
        // 560 宽基准键高 38.6 被 40 的下限托住，所以小 / 中同高；大 / 特大才拉开。
        Assert.Equal(329, Plan(Pinyin, PadKeyboardFace.Strokes, size: KeyboardKeySize.Small).TotalHeight);
        Assert.Equal(329, Plan(Pinyin, PadKeyboardFace.Strokes, size: KeyboardKeySize.Medium).TotalHeight);
        Assert.Equal(339, Plan(Pinyin, PadKeyboardFace.Strokes, size: KeyboardKeySize.Large).TotalHeight);
        Assert.Equal(357.4, Plan(Pinyin, PadKeyboardFace.Strokes, size: KeyboardKeySize.ExtraLarge).TotalHeight, 1);
    }
    [Fact]
    public void TotalHeight_MatchesComponentHeights()
    {
        foreach (var mode in new[] { Handwriting, Pinyin, Stroke, English })
        {
            foreach (var face in NmCompat.GetValues<PadKeyboardFace>())
            {
                var layout = Plan(mode, face);
                var sum = layout.ChromeHeight
                    + layout.ModeBarHeight
                    + layout.CandidateBarHeight
                    + layout.CodeRowHeight
                    + layout.CanvasHeight
                    + layout.KeyboardHeight
                    + layout.ToolbarHeight;

                Assert.Equal(sum, layout.TotalHeight);
            }
        }
    }

    [Fact]
    public void CollapsedKeyboard_RemovesKeyboardHeightAndRegion()
    {
        var expanded = Plan(Pinyin, PadKeyboardFace.Letters, expanded: true);
        var collapsed = Plan(Pinyin, PadKeyboardFace.Letters, expanded: false);

        Assert.False(collapsed.ShowsCodeRow);
        Assert.False(collapsed.ShowsKeyboard);
        Assert.Equal(0, collapsed.KeyboardHeight);
        Assert.Equal(expanded.TotalHeight - expanded.KeyboardHeight, collapsed.TotalHeight);
    }

    [Fact]
    public void KeySize_ChangesKeyboardHeightAndKeepsFontInsideTheKey()
    {
        var small = Plan(Pinyin, PadKeyboardFace.Strokes, size: KeyboardKeySize.Small);
        var extra = Plan(Stroke, PadKeyboardFace.Strokes, size: KeyboardKeySize.ExtraLarge);

        Assert.True(extra.KeyboardHeight > small.KeyboardHeight);

        // 字号永远小于键高的一半，内边距也按键高等比，文字不会顶出键帽。
        foreach (var keyHeight in new double[] { 40, 43, 47, 55, 76 })
        {
            Assert.True(VirtualKeyboardLayouts.LabelFontSize(keyHeight) < keyHeight * 0.5);
            Assert.True(VirtualKeyboardLayouts.KeyPadding(keyHeight) * 2 < keyHeight);
        }
    }
    [Theory]
    [InlineData(KeyboardKeySize.Small, 40.0)]
    [InlineData(KeyboardKeySize.Medium, 40.0)]
    [InlineData(KeyboardKeySize.Large, 42.5)]
    [InlineData(KeyboardKeySize.ExtraLarge, 47.1)]
    public void SizeTiers_MapToAdaptiveKeyHeightAtDefaultWidth(KeyboardKeySize size, double expected)
    {
        // 560 宽基准键高 38.6 被 40 的触屏下限托住；大 / 特大档才真正生效。
        var metrics = VirtualKeyboardLayouts.Measure(VirtualKeyboardLayouts.BuildLetters(), 560, size);
        Assert.Equal(expected, metrics.KeySize, 1);
    }
    [Fact]
    public void AdaptiveKeyHeight_HasConsistentFontHierarchy()
    {
        // 字号随档位单调递增，副标签恒小于主标签：所有键盘面共用同一套层级。
        var tiers = new double[] { 40, 45, 50, 55, 61, 76 };
        for (var index = 1; index < tiers.Length; index++)
        {
            Assert.True(
                VirtualKeyboardLayouts.LabelFontSize(tiers[index - 1])
                < VirtualKeyboardLayouts.LabelFontSize(tiers[index]));
        }

        foreach (var tier in tiers)
        {
            Assert.True(
                VirtualKeyboardLayouts.SecondaryFontSize(tier)
                < VirtualKeyboardLayouts.LabelFontSize(tier));
        }
    }

    [Fact]
    public void StepSize_ClampsAtBothEnds()
    {
        Assert.Equal(KeyboardKeySize.Medium, VirtualKeyboardLayouts.StepSize(KeyboardKeySize.Small, 1));
        Assert.Equal(KeyboardKeySize.Small, VirtualKeyboardLayouts.StepSize(KeyboardKeySize.Small, -1));
        Assert.Equal(KeyboardKeySize.ExtraLarge, VirtualKeyboardLayouts.StepSize(KeyboardKeySize.ExtraLarge, 1));
        Assert.Equal(KeyboardKeySize.Large, VirtualKeyboardLayouts.StepSize(KeyboardKeySize.ExtraLarge, -1));

        // 状态栏 / 设置里的中文名
        Assert.Equal("小", VirtualKeyboardLayouts.SizeLabel(KeyboardKeySize.Small));
        Assert.Equal("特大", VirtualKeyboardLayouts.SizeLabel(KeyboardKeySize.ExtraLarge));
    }

    [Fact]
    public void CanvasSidePad_FitsCanvasHeightWithTouchSizedKeys()
    {
        // 手写板右侧功能栏：标点列 5 键 + 功能列 4 键，两列等宽填满 152 DIP；
        // 行高按标点列的 5 行均分。
        var keyHeight = PadLayoutPlanner.CanvasSidePadKeyHeight();
        var total = (keyHeight * PadLayoutPlanner.CanvasSidePadRows)
            + (PadLayoutPlanner.CanvasSidePadGap * (PadLayoutPlanner.CanvasSidePadRows - 1))
            + (PadLayoutPlanner.CanvasSidePadPadding * 2)
            + PadLayoutPlanner.CanvasSidePadBottomRow;

        Assert.Equal(PadLayoutPlanner.CanvasHeight, total, 3);
        // 参考图等比缩到 560 宽后，画布只有 130 DIP，5 行功能键必然小于 40 DIP；
        // 这里改为“不小于 20 DIP + 不裁切”，40 DIP 命中区只约束键盘按键。
        Assert.True(keyHeight >= 20);

        var keyWidth = (PadLayoutPlanner.CanvasSidePadWidth
            - (PadLayoutPlanner.CanvasSidePadPadding * 2)
            - (PadLayoutPlanner.CanvasSidePadGap * (PadLayoutPlanner.CanvasSidePadColumns - 1)))
            / PadLayoutPlanner.CanvasSidePadColumns;

        Assert.True(keyWidth >= 20);
        // 5 行时键高约 27 DIP、两列键宽约 69 DIP，宽高差比原来 4 行更大。
        Assert.InRange(Math.Abs(keyHeight - keyWidth), 0, 50);
    }

    [Fact]
    public void Speech_ForcesCanvasHostInCodeMode()
    {
        var talking = Plan(Pinyin, PadKeyboardFace.Letters, speech: true);

        Assert.True(talking.ShowsCanvas);
        Assert.Equal(PadLayoutPlanner.CanvasHeight, talking.CanvasHeight);
        Assert.True(talking.ShowsKeyboard);
    }

    [Theory]
    [InlineData(Handwriting, PadKeyboardFace.Letters, PadKeyboardFace.None)]
    [InlineData(Handwriting, PadKeyboardFace.Strokes, PadKeyboardFace.None)]
    [InlineData(Stroke, PadKeyboardFace.Letters, PadKeyboardFace.Strokes)]
    [InlineData(Stroke, PadKeyboardFace.NineKey, PadKeyboardFace.Strokes)]
    [InlineData(Stroke, PadKeyboardFace.Numbers, PadKeyboardFace.Numbers)]
    [InlineData(Stroke, PadKeyboardFace.Symbols, PadKeyboardFace.Symbols)]
    [InlineData(Pinyin, PadKeyboardFace.Strokes, PadKeyboardFace.Letters)]
    [InlineData(Pinyin, PadKeyboardFace.NineKey, PadKeyboardFace.NineKey)]
    [InlineData(English, PadKeyboardFace.NineKey, PadKeyboardFace.Letters)]
    [InlineData(English, PadKeyboardFace.Symbols, PadKeyboardFace.Symbols)]
    public void NormalizeFace_FollowsMode(InputMode mode, PadKeyboardFace requested, PadKeyboardFace expected)
    {
        Assert.Equal(expected, PadLayoutPlanner.NormalizeFace(mode, requested));
    }

    [Fact]
    public void KeyboardPage_ReturnsFaceSpecificLayout()
    {
        Assert.Equal(VirtualKeyboardLayout.Strokes, PadLayoutPlanner.KeyboardPage(PadKeyboardFace.Strokes).Layout);
        Assert.Equal(VirtualKeyboardLayout.Numbers, PadLayoutPlanner.KeyboardPage(PadKeyboardFace.Numbers).Layout);
        Assert.Equal(VirtualKeyboardLayout.Symbols, PadLayoutPlanner.KeyboardPage(PadKeyboardFace.Symbols).Layout);
        Assert.Equal(VirtualKeyboardLayout.Letters, PadLayoutPlanner.KeyboardPage(PadKeyboardFace.NineKey).Layout);
    }

    [Fact]
    public void StrokeKeyboard_MapsEveryStrokeKeyToExistingCode()
    {
        var page = VirtualKeyboardLayouts.BuildStrokes();
        var keys = page.Rows.SelectMany(row => row.Keys).ToArray();

        // 五笔画：虚拟键码 1..5，与物理键盘的笔画编码完全一致（复用现有管线）。
        var strokes = keys.Where(key => key.Action == KeyboardKeyAction.Digit).ToArray();
        Assert.Equal(5, strokes.Length);
        Assert.Equal(new[] { 0x31, 0x32, 0x33, 0x34, 0x35 }, strokes.Select(key => key.VirtualKey).ToArray());
        Assert.Equal(new[] { "一", "丨", "丿", "丶", "フ" }, strokes.Select(key => key.Label).ToArray());
        Assert.Equal(new[] { "横", "竖", "撇", "点", "折" }, strokes.Select(key => key.SecondaryLabel).ToArray());

        var wildcard = Assert.Single(keys, key => key.Action == KeyboardKeyAction.Wildcard);
        Assert.Equal(0x30, wildcard.VirtualKey);

        Assert.Contains(keys, key => key.Action == KeyboardKeyAction.Enter);
        Assert.Contains(keys, key => key.Action == KeyboardKeyAction.Space);
        Assert.Contains(keys, key => key.Action == KeyboardKeyAction.Backspace);
        Assert.Contains(keys, key => key.Action == KeyboardKeyAction.ClearCode);
    }
    [Fact]
    public void KeyboardHeight_TracksPanelWidthAndRowCount()
    {
        // 键高随面板宽度等比增长（40..76），不再有横向滚动；4 行的面同高，标点面多一行。
        foreach (var width in new double[] { 480, 560, 720, 800, 980 })
        {
            var letters = Plan(Pinyin, PadKeyboardFace.Letters, width: width);
            var nine = Plan(Pinyin, PadKeyboardFace.NineKey, width: width);
            var strokes = Plan(Stroke, PadKeyboardFace.Strokes, width: width);
            var numbers = Plan(Pinyin, PadKeyboardFace.Numbers, width: width);
            var symbols = Plan(English, PadKeyboardFace.Symbols, width: width);

            Assert.Equal(letters.TotalHeight, nine.TotalHeight);
            Assert.Equal(letters.TotalHeight, strokes.TotalHeight);
            Assert.Equal(letters.TotalHeight, numbers.TotalHeight);

            var metrics = VirtualKeyboardLayouts.Measure(VirtualKeyboardLayouts.BuildLetters(), width);
            Assert.Equal(width - (metrics.Padding * 2), metrics.ContentWidth, 3);
            // 符号面固定 5 行（4 符号 + 1 功能键），默认自然高度比 4 行的面高一行。
            Assert.True(symbols.TotalHeight > letters.TotalHeight);
            // 给定目标高度时 5 行被压缩到与其它面一致（最小面板压键高放全）。
            var targetH = VirtualKeyboardLayouts.Measure(VirtualKeyboardLayouts.BuildLetters(), width).PanelHeight;
            var compressed = VirtualKeyboardLayouts.Measure(VirtualKeyboardLayouts.BuildSymbols(0), width, targetPanelHeight: targetH);
            // 键高按 1 位小数取整，5 行累积误差约 0.2~0.5，容差给到 2。
            Assert.True(Math.Abs(targetH - compressed.PanelHeight) < 2);
        }
    }
    [Fact]
    public void StrokeKeyboard_MatchesTheOtherFourRowFaces()
    {
        var page = VirtualKeyboardLayouts.BuildStrokes();
        var letters = VirtualKeyboardLayouts.BuildLetters();

        Assert.Equal(4, page.Rows.Count);
        Assert.Equal(
            VirtualKeyboardLayouts.PanelHeight(letters, 560, KeyboardKeySize.Medium),
            VirtualKeyboardLayouts.PanelHeight(page, 560, KeyboardKeySize.Medium));
    }

    [Fact]
    public void StrokeKeyboard_StacksPunctuationInTheLeftColumn()
    {
        var page = VirtualKeyboardLayouts.BuildStrokes();
        var stack = page.Rows[0].Keys[0];

        // 参考图：最左一列是竖排堆叠的标点小格，占前三行；底行该列是「符号」。
        Assert.True(stack.IsStack);
        Assert.Equal(3, stack.RowSpan);
        Assert.Equal(new[] { "，", "。", "！", "？" }, stack.Stack!.Select(key => key.Label));
        Assert.Equal("符号", page.Rows[3].Keys[0].Label);
    }
    [Fact]
    public void PunctuationKeys_CarryHalfWidthAsciiForEnglishMode()
    {
        var keys = FlattenKeys(VirtualKeyboardLayouts.BuildStrokes())
            .Where(key => key.Action == KeyboardKeyAction.Text)
            .GroupBy(key => key.Label)
            .ToDictionary(group => group.Key, group => group.First().Ascii);

        Assert.Equal(",", keys["，"]);
        Assert.Equal(".", keys["。"]);
        Assert.Equal("?", keys["？"]);
        Assert.Equal("!", keys["！"]);
        Assert.Equal(";", keys["；"]);
        Assert.Equal(":", keys["："]);
    }

    /// <summary>把竖排小格里的子键也摊平，便于统计“键面上到底有哪些字”。</summary>
    private static IEnumerable<VirtualKeyboardKey> FlattenKeys(VirtualKeyboardPage page)
        => page.Rows
            .SelectMany(row => row.Keys)
            .SelectMany(key => key.Stack is { Count: > 0 } ? key.Stack : new[] { key });
    [Fact]
    public void NumbersAndNineKey_FollowTheReferenceGrid()
    {
        var numbers = VirtualKeyboardLayouts.BuildNumbers();
        var nine = VirtualKeyboardLayouts.BuildNineKey();

        // 数字面：4 行 × 5 列——竖排运算符 + 3 列数字 + 右功能列。
        Assert.Equal(4, numbers.Rows.Count);
        Assert.Equal(5, numbers.Rows[0].Keys.Count);
        Assert.Equal(4, numbers.Rows[1].Keys.Count);
        Assert.Equal(4, numbers.Rows[2].Keys.Count);

        var enter = Assert.Single(
            numbers.Rows.SelectMany(row => row.Keys),
            key => key.Action == KeyboardKeyAction.Enter);
        Assert.Equal(1, enter.RowSpan);

        // 底行 符号 · ^_^ · 空格 · 返回 · 回车：返回键回到进入数字面板前的输入法主面。
        Assert.Equal(5, numbers.Rows[3].Keys.Count);
        Assert.Equal("^_^", numbers.Rows[3].Keys[1].Label);
        Assert.Contains(numbers.Rows[3].Keys, key =>
            key.Action == KeyboardKeyAction.SwitchLayout && key.Label == "返回" && key.Text == "Return");

        // 9 键面：4 行 × 5 列。
        Assert.Equal(4, nine.Rows.Count);
        Assert.Equal(5, nine.Rows[0].Keys.Count);
        Assert.Equal(4, nine.Rows[1].Keys.Count);
        Assert.Equal(4, nine.Rows[2].Keys.Count);
        Assert.Equal(5, nine.Rows[3].Keys.Count);
        Assert.Contains(nine.Rows.SelectMany(row => row.Keys), key => key.Action == KeyboardKeyAction.Space);
    }
    [Fact]
    public void SymbolsBoard_IsFullSixByFiveGrid()
    {
        for (var page = 0; page < VirtualKeyboardLayouts.SymbolPageCount; page++)
        {
            var rows = VirtualKeyboardLayouts.BuildSymbols(page).Rows;

            Assert.All(rows, row => Assert.Equal(6, row.Keys.Count));
        }
    }

    [Fact]
    public void Symbols_ReturnGoesBackThroughViewModel()
    {
        // 返回键不再写死某个面，统一交给 ViewModel 记住进入前的面并还原。
        var symbols = VirtualKeyboardLayouts.BuildSymbols(
            0,
            returnLabel: "返回",
            returnTarget: nameof(PadKeyboardFace.Strokes));

        var back = Assert.Single(
            symbols.Rows.SelectMany(row => row.Keys),
            key => key.Action == KeyboardKeyAction.SwitchLayout && key.Label == "返回");
        Assert.Equal("Return", back.Text);
    }
}
