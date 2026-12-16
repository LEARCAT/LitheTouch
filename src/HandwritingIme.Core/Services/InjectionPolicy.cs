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
    public const string ReasonAutoSendInput = "自动选择：目标窗口可注入，使用 SendInput";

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

        // Auto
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

        return new InjectionPlan(InjectionChannel.SendInput, ReasonAutoSendInput);
    }
}
