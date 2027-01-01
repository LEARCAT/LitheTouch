using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 上屏通道决策（纯逻辑）。把所有"事实"作为输入，输出该用 SendInput 还是剪贴板，
/// 以及给用户看的原因，方便单元测试与在状态栏解释降级原因。
/// </summary>
public static class InjectionPolicy
{
    public const string ReasonEmptyText = "没有可上屏的文本";
    public const string ReasonForcedClipboard = "设置中指定使用剪贴板粘贴";
    public const string ReasonNoTarget = "未记录到呼出前的目标窗口，改用剪贴板粘贴";
    public const string ReasonSendInputFailed = "上次 SendInput 注入失败，自动改用剪贴板";
    public const string ReasonElevatedTarget = "目标窗口以管理员权限运行，SendInput 会被 UIPI 拦截，改用剪贴板";
    public const string ReasonSendInput = "使用 SendInput 直接注入 Unicode 字符";
    public const string ReasonAutoClipboard = "自动选择：剪贴板粘贴（兼容自绘输入框，通用通道）";
    public const string ReasonClipboardHijacked = "剪贴板内容被远程同步程序改写，已自动改用 SendInput 直接注入";

    /// <summary>
    /// 空字符串没有上屏价值；但空格 / 换行是合法文本（按空格键就是输入一个空格），
    /// 不能当成空内容丢掉。
    /// </summary>
    public static bool IsTextInjectable(string? text)
        => !string.IsNullOrEmpty(text);

    public static InjectionPlan Decide(InjectionContext context)
    {
        NmCompat.ThrowIfNull(context);

        if (!IsTextInjectable(context.Text))
        {
            return new InjectionPlan(InjectionChannel.None, ReasonEmptyText);
        }

        if (context.Requested == InjectionMethod.Clipboard)
        {
            return new InjectionPlan(InjectionChannel.Clipboard, ReasonForcedClipboard);
        }

        var blockedByUipi = context.TargetIsElevated && !context.AppIsElevated;

        if (context.Requested == InjectionMethod.SendInput)
        {
            if (!context.HasTargetWindow)
            {
                return new InjectionPlan(InjectionChannel.Clipboard, ReasonNoTarget);
            }

            if (context.SendInputHadFailed)
            {
                return new InjectionPlan(InjectionChannel.Clipboard, ReasonSendInputFailed);
            }

            if (blockedByUipi)
            {
                return new InjectionPlan(InjectionChannel.Clipboard, ReasonElevatedTarget);
            }

            return new InjectionPlan(InjectionChannel.SendInput, ReasonSendInput);
        }

        // Auto：剪贴板优先（与多文输入法一致）。Ctrl+V 是 Qt / Chromium / AWT / 标准
        // 控件都支持的通用协议；SendInput 的 VK_PACKET 对自绘输入框会“假成功”（API
        // 返回成功但字符不进框），因此不再作为自动首选，仅在用户显式指定时使用。
        // 无目标窗口、管理员目标等情形本来就只能走剪贴板，一并收敛到这里。
        return new InjectionPlan(InjectionChannel.Clipboard, ReasonAutoClipboard);
    }
}
