using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 按输入模式规划手写板的可见区域与高度：
/// <list type="bullet">
/// <item>手写：模式条 + 候选条 + 画布 + 工具栏（不显示键盘）</item>
/// <item>拼音：模式条 + 编码行 + 候选条 + 键盘 + 工具栏（不显示画布）</item>
/// <item>笔画：同拼音，键盘换成五笔画专用键盘</item>
/// <item>英文：同拼音，键盘为 QWERTY</item>
/// <item>数字 / 符号：模式条 + 编码行（提示）+ 候选条 + 数字键盘 + 工具栏（编码行常驻，保证切面不变高）</item>
/// </list>
/// 所有高度都是 DIP 常量，视图逐行绑定，避免 Auto 行累加导致的“算得出、对不上”。
/// 键盘各面统一 5 行（见 <see cref="VirtualKeyboardLayouts.RowCount"/>），
/// 因此同一档位下 26 键 / 9 键 / 笔画 / 数字 / 标点 的面板总高完全相同；
/// 键宽由 <see cref="VirtualKeyboardLayouts.PageUnits"/> 的统一单位尺换算，
/// 错位（QWERTY 1/4、1/2 键宽）与 4×6 标点网格都不会改变这里的行高数据。
/// </summary>
public static class PadLayoutPlanner
{
    /// <summary>外框：1px 边框 ×2 + 10 DIP 内边距 ×2。</summary>
    public const double ChromeHeight = 22;

    /// <summary>
    /// 模式条行高：上方 10 DIP 间距 + 30 DIP 页签内容 + 10 DIP 下间距。
    /// 上方保留 10 DIP 呼吸区（与面板四周内边距同宽），内容区（画布 / 键盘）
    /// 相应减少这 10 DIP，面板总高度不变。
    /// </summary>
    public const double ModeBarHeight = 50;

    /// <summary>
    /// 手写模式同样显示顶部模式页签栏：多文手写面板顶部就是
    /// ⚙ / 拼音 / 手写 / 笔画 / 数字 / ✕ 这一排输入模式按钮（见参考图）。
    /// 底部状态栏仍按参考图移除，入口移到右键菜单，功能不丢。
    /// </summary>
    public const double HandwritingModeBarHeight = ModeBarHeight;
    public const double HandwritingToolbarHeight = 0;

    /// <summary>
    /// 键盘模式按多文参考图复刻：只有「顶栏 + 候选条 + 键盘」三段，
    /// 没有编码行、目标工具栏、键盘抬头行。这三处高度归零，
    /// 被移除的入口（语音 / 收起键盘 / 键盘尺寸 / 26 键切换）移到右键菜单，功能不丢。
    /// </summary>
    public const double KeyboardCodeRowHeight = 0;
    public const double KeyboardToolbarHeight = 0;

    /// <summary>手写板右侧功能栏的列数：两列（标点列 5 键 + 功能列 4 键）。</summary>
    public const int CanvasSidePadColumns = 2;

    /// <summary>手写板右侧功能栏的行数：标点列 5 行（123 / ， / 。 / 符号 / ↵）。</summary>
    public const int CanvasSidePadRows = 5;

    /// <summary>手写板右侧功能栏的键间距 / 内边距。</summary>
    public const double CanvasSidePadGap = 6;

    public const double CanvasSidePadPadding = 4;

    /// <summary>
    /// 手写板右侧功能栏宽度（DIP）：两列各约 62 DIP 键宽 + 间距 + 内边距，
    /// 与原来的 2 列 4 行样式一致，总高仍由画布高度均分决定。
    /// </summary>
    public const double CanvasSidePadWidth = 152;

    /// <summary>右侧功能栏单个键的高度（DIP）：画布高度扣掉内边距与行距后四等分。</summary>
    /// <summary>手写板底部功能行占掉的高度（48 键 + 8 间距）。</summary>
    public const double CanvasSidePadBottomRow = 0;

    public static double CanvasSidePadKeyHeight(double canvasHeight = CanvasHeight)
        => (canvasHeight - CanvasSidePadBottomRow - (CanvasSidePadPadding * 2)
            - (CanvasSidePadGap * (CanvasSidePadRows - 1)))
           / CanvasSidePadRows;

    /// <summary>
    /// 候选条行高固定为 64 DIP：顶栏下方位置不随候选有无、编码行显隐而跳动。
    /// 加高候选框让候选字更醒目；窗口总高度仍由 PadHeight 决定，内容区据此缩小，
    /// 四行结构、各区域顺序与按钮位置均保持不变。
    /// 内部编码文字与候选字共用这一块高度，字号由视图按可用宽高自适应。
    /// </summary>
    public const double CandidateBarHeight = 64;

    /// <summary>编码行行高（38 内容 + 8 下边距）。</summary>
    public const double CodeRowHeight = 46;

    /// <summary>工具栏行高（8 上边距 + 38 内容）。</summary>
    public const double ToolbarHeight = 46;

    /// <summary>手写画布高度（也是语音面板高度）。</summary>
    public const double CanvasHeight = 168;

    /// <summary>
    /// 键盘抬头行高度。多文复刻后键盘没有抬头行（26/9 键、键盘尺寸、收起键盘入口
    /// 已移到右键菜单），此处归零；保留常量以免视图/测试中的引用失效。
    /// </summary>
    public const double KeyboardHeaderHeight = 0;

    /// <summary>把“请求的键盘面”收敛成当前模式真正允许的面。</summary>
    public static PadKeyboardFace NormalizeFace(InputMode mode, PadKeyboardFace face)
    {
        switch (mode)
        {
            case InputMode.Handwriting:
                // 手写模式不显示键盘。
                return PadKeyboardFace.None;

            case InputMode.Stroke:
                // 笔画模式固定五笔画键盘，数字 / 符号仍是它的二级面板。
                return face is PadKeyboardFace.Numbers or PadKeyboardFace.Symbols
                    ? face
                    : PadKeyboardFace.Strokes;

            case InputMode.EnglishSymbol:
                return face is PadKeyboardFace.Numbers or PadKeyboardFace.Symbols
                    ? face
                    : PadKeyboardFace.Letters;

            default:
                return face switch
                {
                    PadKeyboardFace.NineKey => PadKeyboardFace.NineKey,
                    PadKeyboardFace.Numbers => PadKeyboardFace.Numbers,
                    PadKeyboardFace.Symbols => PadKeyboardFace.Symbols,
                    _ => PadKeyboardFace.Letters,
                };
        }
    }

    /// <summary>
    /// 编码行在编码类模式的所有键盘面下都保留：
    /// 数字 / 标点面板虽然不能输入编码，但收起编码行会让面板突然变矮 46 DIP。
    /// 统一规格要求“切面不变高”，因此这里改为常驻，内容换成提示文案。
    /// </summary>
    public static bool ShowsCodeRow(PadKeyboardFace face)
        => face != PadKeyboardFace.None;

    /// <summary>某个键盘面对应的键盘页（视图渲染与高度计算共用，避免两处各写一份）。</summary>
    public static VirtualKeyboardPage KeyboardPage(PadKeyboardFace face)
        => face switch
        {
            PadKeyboardFace.NineKey => VirtualKeyboardLayouts.BuildNineKey(),
            PadKeyboardFace.Numbers => VirtualKeyboardLayouts.BuildNumbers(),
            PadKeyboardFace.Symbols => VirtualKeyboardLayouts.BuildSymbols(0),
            PadKeyboardFace.Strokes => VirtualKeyboardLayouts.BuildStrokes(),
            _ => VirtualKeyboardLayouts.BuildLetters(),
        };

    /// <summary>
    /// 键盘整块高度（含抬头行），键盘折叠或手写模式时为 0。
    /// <paramref name="panelWidth"/> 是键盘可用宽度：键高由它按 10 列基准换算后夹在 40..76，
    /// 所以窗口拉宽时键盘区随之变高，拉窄时按键到 40 后改为横向滚动。
    /// </summary>
    public static double KeyboardHeightFor(
        PadKeyboardFace face,
        bool expanded,
        KeyboardKeySize keySize,
        double panelWidth = VirtualKeyboardLayouts.DefaultPanelWidth,
        double targetPanelHeight = 0)
    {
        if (!expanded || face == PadKeyboardFace.None)
        {
            return 0;
        }

        return KeyboardHeaderHeight
            + VirtualKeyboardLayouts.PanelHeight(KeyboardPage(face), panelWidth, keySize, targetPanelHeight);
    }

    /// <summary>规划一次布局。<paramref name="speechActive"/> 时即使不是手写模式也要给语音面板留出画布区域。</summary>
    public static PadLayout Plan(
        InputMode mode,
        PadKeyboardFace face,
        bool keyboardExpanded,
        KeyboardKeySize keySize,
        bool speechActive = false,
        double canvasHeight = CanvasHeight,
        double panelWidth = VirtualKeyboardLayouts.DefaultPanelWidth,
        double targetKeyboardHeight = 0)
    {
        var resolved = NormalizeFace(mode, face);
        // 手写面板与键盘面板一样保留顶部模式页签栏（多文手写模式顶部也有
        // ⚙ 拼音 手写 笔画 数字 ✕）；只有底部状态栏按参考图移除。
        var isHandwriting = mode == InputMode.Handwriting;
        var modeBarHeight = isHandwriting ? HandwritingModeBarHeight : ModeBarHeight;
        // 多文复刻：手写与键盘模式都没有底部目标工具栏。
        var toolbarHeight = isHandwriting ? HandwritingToolbarHeight : KeyboardToolbarHeight;

        var regions = new List<PadRegion> { PadRegion.ModeBar };

        double codeRow = 0;
        double canvas = 0;
        double keyboard = 0;
        var canvasHost = canvasHeight > 0 ? canvasHeight : CanvasHeight;

        if (isHandwriting)
        {
            regions.Add(PadRegion.CandidateBar);
            regions.Add(PadRegion.Canvas);
            canvas = canvasHost;
        }
        else
        {
            // 多文键盘面板没有独立的编码行：拼音编码直接显示在候选条里，
            // 候选条上方不留任何提示/编码条，贴着顶栏。
            // 保留 ShowsCodeRow 判断仅为键盘面合法性（None 时不显示），高度恒为 0。
            if (ShowsCodeRow(resolved))
            {
                codeRow = KeyboardCodeRowHeight;
            }

            regions.Add(PadRegion.CandidateBar);

            keyboard = KeyboardHeightFor(resolved, keyboardExpanded, keySize, panelWidth, targetKeyboardHeight);
            if (keyboard > 0)
            {
                regions.Add(PadRegion.Keyboard);
            }

            if (speechActive)
            {
                // 语音面板挂在画布区域，非手写模式临时借一块同样大小的宿主。
                regions.Add(PadRegion.Canvas);
                canvas = canvasHost;
            }
        }

        // 多文参考图：手写与键盘面板都没有底部目标工具栏（目标窗口提示 +
        // 清空编码 / 语音 / 收起键盘 / 隐藏按钮组），这些入口统一移到右键菜单。
        // 因此任何模式下都不加入 Toolbar 区域。

        return new PadLayout(
            mode,
            resolved,
            regions,
            modeBarHeight,
            CandidateBarHeight,
            codeRow,
            canvas,
            keyboard,
            toolbarHeight,
            ChromeHeight);
    }
}
