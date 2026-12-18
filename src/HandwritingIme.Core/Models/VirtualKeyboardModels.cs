namespace HandwritingIme.Core.Models;

/// <summary>虚拟键盘的页面布局。</summary>
public enum VirtualKeyboardLayout
{
    /// <summary>26 键 QWERTY（拼音 / 英文）。</summary>
    Letters = 0,

    /// <summary>3×4 数字键盘（身份证 / 金额 / 手机号）。</summary>
    Numbers = 1,

    /// <summary>标点 / 符号面板（分页）。</summary>
    Symbols = 2,

    /// <summary>五笔画专用键盘（笔画模式）。</summary>
    Strokes = 3,
}

/// <summary>拼音键盘的编码布局：26 键全拼，或 9 键（T9）数字键盘。</summary>
public enum PinyinKeyboardLayoutMode
{
    Qwerty26 = 0,
    T9Nine = 1,
}

/// <summary>
/// 按键大小档位（触屏命中区）。四档统一作用在“键高 + 键宽基准 + 行距 + 边距”上，
/// 所有键盘面共用同一档位，切换键盘面时面板高度不变。
/// </summary>
public enum KeyboardKeySize
{
    /// <summary>小：40 DIP（命中区下限，最省空间）。</summary>
    Small = 0,

    /// <summary>中：46 DIP（默认）。</summary>
    Medium = 1,

    /// <summary>大：54 DIP。</summary>
    Large = 2,

    /// <summary>特大：62 DIP（大屏 / 戴手套 / 触屏笔误触多时）。</summary>
    ExtraLarge = 3,
}

/// <summary>按键语义。视图层只负责把语义交给 ViewModel，不直接操作文本。</summary>
public enum KeyboardKeyAction
{
    /// <summary>字母键（A-Z），按键值对应的虚拟键码交给现有编码管线。</summary>
    Letter = 0,

    /// <summary>数字键：T9 编码，或候选选择（由 ViewModel 按当前布局决定）。</summary>
    Digit = 1,

    /// <summary>直接输出字符（标点 / 符号），走 CommitSymbol 管线。</summary>
    Text = 2,

    Shift = 3,
    Backspace = 4,
    Space = 5,
    Enter = 6,

    /// <summary>中 / 英切换。</summary>
    SwitchLanguage = 7,

    /// <summary>切换页面，<see cref="VirtualKeyboardKey.Text"/> 保存目标布局名。</summary>
    SwitchLayout = 8,

    PagePrevious = 9,
    PageNext = 10,

    /// <summary>通配键（笔画模式的 *），复用现有编码管线。</summary>
    Wildcard = 11,

    /// <summary>清空当前编码（参考图笔画面的「重输」）。</summary>
    ClearCode = 12,

    /// <summary>纯占位（参考图里数字 / 笔画面把数字块与右侧功能列隔开的那道空档）。</summary>
    Spacer = 13,

    /// <summary>
    /// 分词：在拼音 / 九键编码中插入音节分隔符（'），例如 xi + 分词 + an → xi'an（西安）。
    /// 无编码 / 英文模式下由键盘视图回退为 Shift，保留大小写切换能力。
    /// </summary>
    Segment = 14,

    /// <summary>
    /// 组词：五笔画的一次性分隔符。先把第一段笔画视为第一个字，按一下后继续写第二个字，
    /// 候选区按两段笔画拼接查词组；上屏或清空后状态自动结束。
    /// </summary>
    GroupWord = 15,

    /// <summary>
    /// 英文模式专用：字母 / 单词切换。
    /// 字母模式（默认）字母直接上屏；单词模式走候选词，点候选再上屏。
    /// </summary>
    WordModeToggle = 16,
}

/// <summary>
/// 一个虚拟按键。<see cref="Weight"/> 是横向宽度权重（10 = 普通键）；
/// <see cref="SecondaryLabel"/> 用于 T9 键下方的 abc 提示或 Shift 后的副符号；
/// <see cref="Ascii"/> 是标点键在英文模式下的半角形式（中文模式用 <see cref="Text"/>）。
/// </summary>
public sealed record VirtualKeyboardKey(
    string Label,
    KeyboardKeyAction Action,
    string? Text = null,
    int Weight = 10,
    int VirtualKey = 0,
    string? SecondaryLabel = null,
    string? Ascii = null,
    int RowSpan = 1,
    IReadOnlyList<VirtualKeyboardKey>? Stack = null,
    bool ShowLabel = false)
{
    public bool IsCharacter => Action is KeyboardKeyAction.Letter or KeyboardKeyAction.Digit or KeyboardKeyAction.Text;

    /// <summary>回车语义但显示文字（笔画面的「组词」），而不是默认的回车图标。</summary>
    public bool ShowLabelText => ShowLabel;

    /// <summary>竖排小格（参考图笔画面的标点列）：一个格子内上下堆叠多个可点小键。</summary>
    public bool IsStack => Stack is { Count: > 0 };
}

/// <summary>
/// 键盘的一行。<see cref="Indent"/> 是整行右移量，单位是“一个标准键宽”的倍数：
/// 0.25 表示右移 1/4 键宽（QWERTY 字母区的标准错位），0 表示与上一行左对齐。
/// </summary>
public sealed record VirtualKeyRow(IReadOnlyList<VirtualKeyboardKey> Keys, double Indent = 0);

/// <summary>一页键盘布局。</summary>
public sealed record VirtualKeyboardPage(
    VirtualKeyboardLayout Layout,
    string Title,
    IReadOnlyList<VirtualKeyRow> Rows,
    string PageIndicator = "")
{
    public bool IsEmpty => Rows.Count == 0;
}
