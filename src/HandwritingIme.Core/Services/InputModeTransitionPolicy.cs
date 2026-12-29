using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 输入模式与「中 / 英 / 单词」切换的纯逻辑状态机。
/// ViewModel 与虚拟键盘共用这些规则，避免状态残留与延迟计时器造成幽灵切换。
/// </summary>
public static class InputModeTransitionPolicy
{
    public enum LanguageToggleAction
    {
        None,
        /// <summary>拼音 ⇄ 英文。</summary>
        ToggleLanguage,
        /// <summary>英文 ⇄ 单词。</summary>
        ToggleWordMode,
        /// <summary>英文态：等待双击判定。</summary>
        DoubleClickPending,
    }

    /// <summary>
    /// 离开英文模式时必须清零「单词」子态。
    /// 否则残留的 IsEnglishWordMode 会让拼音态点「中文·英」先走 ToggleEnglishWordMode
    /// （被 !IsEnglishMode 拦下）而毫无反应。
    /// </summary>
    public static bool ShouldClearEnglishWordMode(InputMode targetMode)
        => targetMode != InputMode.EnglishSymbol;

    /// <summary>
    /// 顶栏第一页签在英文态复用：从英文态进入数字 / 符号二级面时，
    /// 第一页签仍显示「英文」但不高亮，点它应恢复英文主面而不是切回拼音。
    /// </summary>
    public static InputMode ResolveFirstModeTabTarget(InputMode currentMode, bool firstTabActive)
        => currentMode == InputMode.EnglishSymbol && !firstTabActive
            ? InputMode.EnglishSymbol
            : InputMode.Pinyin;

    /// <summary>
    /// 「中文·英 / 英文·中 / 单词模式」键单击动作判定。
    /// 必须先按当前 InputMode 判断，不能只看可能残留的 IsEnglishWordMode。
    /// </summary>
    public static LanguageToggleAction DecideLanguageToggleClick(
        InputMode currentMode, bool isEnglishWordMode, bool clickPending)
    {
        if (currentMode == InputMode.EnglishSymbol)
        {
            return isEnglishWordMode || clickPending
                ? LanguageToggleAction.ToggleWordMode
                : LanguageToggleAction.DoubleClickPending;
        }

        return LanguageToggleAction.ToggleLanguage;
    }

    /// <summary>
    /// 英文态单击延迟计时器到期时，只有仍处于英文态才允许执行「英文→中文」回退，
    /// 防止用户在 250ms 内切换了模式后发生幽灵切换。
    /// </summary>
    public static bool ShouldApplyPendingLanguageToggle(InputMode modeAtExpiry)
        => modeAtExpiry == InputMode.EnglishSymbol;

    /// <summary>
    /// 刚切进英文态的短暂保护窗口（毫秒）。此时再次点到语言切换键，多半是
    /// 触摸 / 鼠标双通道的重复点击或用户连点确认，必须忽略，不能启动
    /// 「250ms 后自动回中文」的单击判定，否则表现为「刚切到英文又自己变回中文」。
    /// </summary>
    public const long EnglishEntryGuardMs = 260;

    public static bool ShouldIgnoreRapidRepeatAfterEnteringEnglish(long elapsedMs)
        => elapsedMs >= 0 && elapsedMs < EnglishEntryGuardMs;
}
