namespace HandwritingIme.Core.Models;

/// <summary>
/// 面板上可以显示的区域。顺序即从上到下的排列顺序，布局规划器按模式挑选其中若干块。
/// </summary>
public enum PadRegion
{
    /// <summary>模式切换条（手写 / 拼音 / 笔画 / 英文）。</summary>
    ModeBar,

    /// <summary>候选条（所有模式都显示）。</summary>
    CandidateBar,

    /// <summary>编码行（拼音 / 笔画 / 英文显示当前输入）。</summary>
    CodeRow,

    /// <summary>手写画布；语音录音 / 结果评审也用它作为宿主区域。</summary>
    Canvas,

    /// <summary>虚拟键盘。</summary>
    Keyboard,

    /// <summary>工具栏。</summary>
    Toolbar,
}

/// <summary>
/// 虚拟键盘当前呈现的“面”。数字 / 符号是键盘内部的二级面板，与输入模式解耦：
/// 例如拼音模式下也能切到数字键盘输入手机号。
/// </summary>
public enum PadKeyboardFace
{
    /// <summary>不显示键盘（手写模式）。</summary>
    None,

    /// <summary>26 键 QWERTY。</summary>
    Letters,

    /// <summary>9 键 T9 拼音。</summary>
    NineKey,

    /// <summary>3×4 数字键盘。</summary>
    Numbers,

    /// <summary>标点 / 符号分页面板。</summary>
    Symbols,

    /// <summary>五笔画专用键盘。</summary>
    Strokes,
}

/// <summary>
/// 一次布局规划的结果：每个区域是否显示、各自占多高、窗口总高度。
/// 纯数据，视图层把行高与窗口高度都绑定到它，保证“算出来的高度”和“真实渲染”一致。
/// </summary>
public sealed record PadLayout(
    InputMode Mode,
    PadKeyboardFace Face,
    IReadOnlyList<PadRegion> Regions,
    double ModeBarHeight,
    double CandidateBarHeight,
    double CodeRowHeight,
    double CanvasHeight,
    double KeyboardHeight,
    double ToolbarHeight,
    double ChromeHeight)
{
    /// <summary>该区域是否显示。隐藏区域的对应高度为 0。</summary>
    public bool Shows(PadRegion region) => Regions.Contains(region);

    public bool ShowsCanvas => Shows(PadRegion.Canvas);

    public bool ShowsCodeRow => Shows(PadRegion.CodeRow);

    public bool ShowsKeyboard => Shows(PadRegion.Keyboard);

    public bool IsKeyboardExpanded => ShowsKeyboard;

    /// <summary>窗口总高度（DIP）：窗口 Height 直接绑定到它。</summary>
    public double TotalHeight =>
        ChromeHeight + ModeBarHeight + CandidateBarHeight + CodeRowHeight + CanvasHeight + KeyboardHeight + ToolbarHeight;
}
