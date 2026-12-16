namespace HandwritingIme.Core.Models;

/// <summary>实际上屏通道。</summary>
public enum InjectionChannel
{
    /// <summary>没有可上屏内容，或无法上屏。</summary>
    None = 0,

    /// <summary>SendInput 逐字符注入 Unicode。</summary>
    SendInput = 1,

    /// <summary>写入剪贴板后发送 Ctrl+V。</summary>
    Clipboard = 2,

    /// <summary>交给当前 TSF 文本服务写入文档。</summary>
    Tsf = 3,
}

/// <summary>
/// 上屏决策所需的全部事实。<see cref="HasTargetWindow"/> 表示呼出手写板时是否记录到前台窗口。
/// </summary>
public sealed record InjectionContext(
    string Text,
    InjectionMethod Requested,
    bool HasTargetWindow,
    bool TargetIsElevated = false,
    bool AppIsElevated = false,
    bool SendInputHadFailed = false);

/// <summary>上屏决策结果，附带人类可读的原因（用于状态栏/托盘气泡）。</summary>
public sealed record InjectionPlan(InjectionChannel Channel, string Reason)
{
    public bool CanInject => Channel != InjectionChannel.None;
}
