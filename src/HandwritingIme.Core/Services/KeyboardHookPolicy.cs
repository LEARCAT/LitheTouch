using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>键盘挂钩工作模式。</summary>
public enum KeyboardHookMode
{
    /// <summary>默认：只有面板可见且确实需要时才拦截 Esc / 选号 / 翻页 / 有编码时的退格，字母等可打印字符一律放行。</summary>
    Minimal = 0,

    /// <summary>高级：在 Minimal 之上再接管字母键，方便用物理键盘直接打拼音/英文（会吞掉字母）。</summary>
    CaptureLetters = 1,

    /// <summary>完全关闭：不安装任何键盘钩子，只依赖面板内虚拟键盘与鼠标。</summary>
    Off = 2,
}

/// <summary>单个按键的处置结果。</summary>
public enum KeyDisposition
{
    /// <summary>放行给目标窗口（必须 CallNextHookEx）。</summary>
    PassThrough = 0,

    /// <summary>由输入法消费，不再传给目标窗口。</summary>
    Intercept = 1,
}

/// <summary>决策所需的输入板状态快照（不含任何 UI 类型，便于单测）。</summary>
public readonly record struct KeyboardHookState(
    KeyboardHookMode Mode,
    bool PadVisible,
    InputMode InputMode,
    bool HasCode,
    bool HasCandidates,
    int CandidateCount,
    int PageCount,
    bool CommaPeriodPaging = true)
{
    public bool IsCodeMode => InputMode is InputMode.Pinyin or InputMode.Stroke or InputMode.EnglishSymbol;

    public bool CanPage => PageCount > 1;
}

/// <summary>
/// 低级键盘钩子的放行规则。核心原则：
/// 1. 面板不可见 / 钩子关闭 → 一律放行；
/// 2. 任何修饰键组合（Ctrl / Alt / Win）都留给目标程序；
/// 3. 未处理的按键必须放行，绝不吞掉可打印字符；
/// 4. 只有 Esc、候选数字、翻页键、有编码时的退格/空格/回车才拦截。
/// </summary>
public static class KeyboardHookPolicy
{
    public const int VkBack = 0x08;
    public const int VkTab = 0x09;
    public const int VkReturn = 0x0D;
    public const int VkEscape = 0x1B;
    public const int VkSpace = 0x20;
    public const int VkLeft = 0x25;
    public const int VkUp = 0x26;
    public const int VkRight = 0x27;
    public const int VkDown = 0x28;
    public const int Vk0 = 0x30;
    public const int Vk9 = 0x39;
    public const int VkA = 0x41;
    public const int VkZ = 0x5A;
    public const int VkComma = 0xBC;
    public const int VkPeriod = 0xBE;
    public const int VkLeftBracket = 0xDB;
    public const int VkRightBracket = 0xDD;

    /// <summary>钩子是否需要在当前状态安装（隐藏面板时必须为 false，调用方要立即卸载）。</summary>
    public static bool ShouldInstall(KeyboardHookMode mode, bool padVisible)
        => mode != KeyboardHookMode.Off && padVisible;

    public static KeyDisposition Decide(
        in KeyboardHookState state,
        int virtualKey,
        bool control = false,
        bool alt = false,
        bool win = false)
    {
        if (state.Mode == KeyboardHookMode.Off || !state.PadVisible)
        {
            return KeyDisposition.PassThrough;
        }

        // 修饰键组合属于目标程序（Ctrl+C / Alt+Tab / Win+…）。
        if (control || alt || win)
        {
            return KeyDisposition.PassThrough;
        }

        if (virtualKey == VkEscape)
        {
            return KeyDisposition.Intercept;
        }

        // 退格只在有未上屏编码时才拦截；手写模式下退格仍然属于目标窗口。
        if (virtualKey == VkBack)
        {
            return state.IsCodeMode && state.HasCode ? KeyDisposition.Intercept : KeyDisposition.PassThrough;
        }

        // 选号键：只在该数字确实能选中候选时才拦截。
        if (virtualKey is >= Vk0 and <= Vk9 && state.HasCandidates)
        {
            var index = virtualKey == Vk0 ? 10 : virtualKey - Vk0;
            return index <= state.CandidateCount ? KeyDisposition.Intercept : KeyDisposition.PassThrough;
        }

        // 翻页键：只有多页时才拦截。
        if (state.CanPage && IsPageKey(state, virtualKey))
        {
            return KeyDisposition.Intercept;
        }

        if (virtualKey == VkSpace)
        {
            // 空格既是首选上屏键，也是可打印字符：只有正在组词 / 有候选时才拦截。
            return state.HasCandidates || (state.IsCodeMode && state.HasCode)
                ? KeyDisposition.Intercept
                : KeyDisposition.PassThrough;
        }

        if (virtualKey == VkReturn)
        {
            return state.IsCodeMode && state.HasCode
                ? KeyDisposition.Intercept
                : KeyDisposition.PassThrough;
        }

        if (state.Mode == KeyboardHookMode.CaptureLetters
            && state.IsCodeMode
            && virtualKey is >= VkA and <= VkZ)
        {
            return KeyDisposition.Intercept;
        }

        return KeyDisposition.PassThrough;
    }

    /// <summary>该键是否属于“翻页键”（左右方向键 / 方括号 / 逗号句号）。</summary>
    public static bool IsPageKey(in KeyboardHookState state, int virtualKey)
    {
        switch (virtualKey)
        {
            case VkLeft:
            case VkRight:
            case VkLeftBracket:
            case VkRightBracket:
                return true;
            case VkComma:
            case VkPeriod:
                return state.CommaPeriodPaging;
            default:
                return false;
        }
    }
}
