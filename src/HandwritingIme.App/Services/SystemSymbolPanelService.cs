using HandwritingIme.App.Interop;

namespace HandwritingIme.App.Services;

/// <summary>
/// 打开 Windows 系统表情 / 符号面板（Win+.），把"更多符号"补齐全交给系统面板：
/// 用户在系统面板里选的符号会直接进入当前前台窗口。
///
/// 关键顺序：我们的手写板是 WS_EX_NOACTIVATE，点击面板按钮不会改变前台窗口，
/// 但保险起见先把已记录的上屏目标切回前台，确保符号落在用户正在输入的窗口，
/// 而不是手写板自己。系统面板是 Win11 内置能力，绝大多数 Windows 10 1809+ 都支持。
/// </summary>
public sealed class SystemSymbolPanelService
{
    private readonly Func<TextCommitService> _commitAccessor;

    public SystemSymbolPanelService(Func<TextCommitService> commitAccessor)
    {
        _commitAccessor = commitAccessor;
    }

    /// <summary>
    /// 打开系统符号面板。返回是否成功发出 Win+. 组合键。
    /// </summary>
    public bool Open()
    {
        try
        {
            // 先把上屏目标切回前台，保证系统面板选的符号输入到正确的窗口。
            var target = _commitAccessor().CurrentTarget;
            if (target.IsValid && target.Handle != IntPtr.Zero
                && NativeMethods.IsWindow(target.Handle))
            {
                NativeMethods.SetForegroundWindow(target.Handle);
                System.Threading.Thread.Sleep(60);
            }

            return InputSender.OpenSystemSymbolPanel();
        }
        catch (Exception ex)
        {
            ErrorLog.AppendException("打开系统符号面板失败", ex);
            return false;
        }
    }
}
