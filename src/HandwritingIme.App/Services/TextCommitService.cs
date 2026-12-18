using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using HandwritingIme.App.Interop;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Services;

/// <summary>呼出手写板之前的前台窗口（上屏目标）。</summary>
public sealed record TargetWindow(IntPtr Handle, string Title, bool IsElevated)
{
    public static TargetWindow None { get; } = new(IntPtr.Zero, string.Empty, false);

    public bool IsValid => Handle != IntPtr.Zero;

    public string DisplayName => IsValid
        ? $"{Title}{(IsElevated ? " [管理员]" : string.Empty)}".Trim()
        : "未记录";
}

public sealed record InjectionOutcome(bool Success, InjectionChannel Channel, string Message);

/// <summary>
/// 上屏服务：记录目标窗口 → 按 InjectionPolicy 决策 → SendInput 或剪贴板，并做失败回退。
/// 这是唯一会"写"到别的应用的组件，异常全部兜底为 InjectionOutcome。
/// </summary>
public sealed class TextCommitService
{
    private readonly bool _appIsElevated = WindowInterop.IsCurrentProcessElevated();
    private readonly DispatcherTimer _targetTracker;
    // 上屏是「写剪贴板 + 抢前台 + 发合成按键」的共享状态操作，文本与控制键必须串行，
    // 否则快速连按时两类按键交错发往目标程序，可能收到错乱序列。
    private readonly SemaphoreSlim _commitGate = new(1, 1);
    private IntPtr _focusHandle;

    public TextCommitService()
    {
        // 持续记录“最后一个真实前台窗口”：从托盘 / 悬浮球打开面板时也能拿到上屏目标，
        // 避免状态栏一直是“未记录”而被迫走剪贴板粘贴。
        _targetTracker = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(250),
        };
        _targetTracker.Tick += (_, _) => RefreshTargetFromForeground();
    }

    public TargetWindow CurrentTarget { get; private set; } = TargetWindow.None;

    /// <summary>手写板窗口句柄，用于在记录前景窗口时排除自身。</summary>
    public IntPtr PadHandle { get; set; }

    public void StartTracking() => _targetTracker.Start();

    public void StopTracking() => _targetTracker.Stop();

    /// <summary>记录当前前台窗口作为上屏目标（在显示手写板之前调用）。</summary>
    public TargetWindow CaptureForegroundWindow()
    {
        RefreshTargetFromForeground();
        return CurrentTarget;
    }

    private void RefreshTargetFromForeground()
    {
        var handle = WindowInterop.GetForegroundWindow();
        if (handle == IntPtr.Zero || handle == PadHandle)
        {
            return;
        }

        // 自己的窗口（手写板 / 设置 / 悬浮球 / 托盘菜单）和任务栏不算目标，保留上一个真实目标。
        if (WindowInterop.IsOwnProcessWindow(handle) || WindowInterop.IsShellWindow(handle))
        {
            return;
        }

        // 即使前台窗口没变，也要刷新它内部真正有焦点的控件：用户可能在同一窗口里
        // 从一个输入框切到另一个，或在呼出面板后焦点从编辑框退到顶层窗口。
        // 只在窗口切换时记录一次的话，上屏 / 空格 / 退格会继续发给旧控件，表现为"偶尔没反应"。
        RefreshFocusHandle(handle);

        if (handle == CurrentTarget.Handle)
        {
            return;
        }

        CurrentTarget = new TargetWindow(
            handle,
            WindowInterop.GetWindowTitle(handle),
            WindowInterop.IsProcessElevated(handle));
    }

    /// <summary>记录目标窗口里真正有焦点的输入框（点击 NOACTIVATE 面板会让它退回顶层窗口）。</summary>
    private void RefreshFocusHandle(IntPtr handle)
    {
        var threadId = NativeMethods.GetWindowThreadProcessId(handle, out var processId);
        var info = new NativeMethods.GUITHREADINFO
        {
            cbSize = Marshal.SizeOf<NativeMethods.GUITHREADINFO>(),
        };
        _focusHandle = NativeMethods.GetGUIThreadInfo(threadId, ref info)
            && info.hwndFocus != IntPtr.Zero
            && NativeMethods.GetWindowThreadProcessId(info.hwndFocus, out var focusProcessId) != 0
            && focusProcessId == processId
            ? info.hwndFocus
            : IntPtr.Zero;
    }

    public async Task<InjectionOutcome> CommitAsync(string text, InjectionMethod method, CancellationToken cancellationToken = default)
    {
        await _commitGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            return await CommitCoreAsync(text, method, cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            _commitGate.Release();
        }
    }

    private async Task<InjectionOutcome> CommitCoreAsync(string text, InjectionMethod method, CancellationToken cancellationToken)
    {
        var plan = InjectionPolicy.Decide(new InjectionContext(
            text,
            method,
            CurrentTarget.IsValid,
            CurrentTarget.IsElevated,
            _appIsElevated));

        if (!plan.CanInject)
        {
            return new InjectionOutcome(false, plan.Channel, plan.Reason);
        }

        var outcome = plan.Channel == InjectionChannel.SendInput
            ? await InjectWithSendInputAsync(text, method, plan, cancellationToken).ConfigureAwait(true)
            : await InjectWithClipboardAsync(text, plan, cancellationToken).ConfigureAwait(true);

        // 读回仅作日志观测，不改道：自绘控件读回不可靠，读到非空但不含注入文字时
        // 自动改道会在面板已收起的情况下重复注入。可靠性由“剪贴板优先”本身保证。
        if (outcome.Success)
        {
            var verified = VerifyByReadBack(text);
            System.Diagnostics.Debug.WriteLine($"上屏读回观测：命中={verified?.ToString() ?? "不可读"} 通道={outcome.Channel}");
        }

        return outcome;
    }

    /// <summary>
    /// 读回观测：读取目标输入框文本，判断是否包含刚注入的文字。
    /// 返回 null 表示无法读回（自绘控件），true/false 为可读控件的命中结果。
    /// </summary>
    private bool? VerifyByReadBack(string injectedText)
    {
        var focus = _focusHandle != IntPtr.Zero && NativeMethods.IsWindow(_focusHandle)
            ? _focusHandle
            : CurrentTarget.Handle;
        var current = NativeMethods.TryReadWindowText(focus);
        if (string.IsNullOrEmpty(current))
        {
            return null;
        }

        return current.Contains(injectedText, StringComparison.Ordinal);
    }

    /// <summary>
    /// 直接虚拟键快通道：数字 / 英文前缀字母 / 空格用真实虚拟键发给目标窗口。
    ///
    /// 多文这类 TSF 输入法是在目标进程内部通过编辑会话提交文本，既不写剪贴板，
    /// 也不抢前台、不查 UIA，所以快速连点仍然跟手且不会冲击 Java AWT。
    /// 外部悬浮输入法做不到进程内提交，但这些字符没有编码态，直接发 VK 与物理
    /// 键盘完全等价，可以绕开「写剪贴板 + Ctrl+V + 读回」这条重路径。
    /// 仍与文本上屏共用串行闸，保证和前后候选 / 汉字上屏顺序不乱。
    /// </summary>
    private async Task<InjectionOutcome> SendDirectKeyAsync(
        int virtualKey,
        bool shift,
        string successMessage,
        string failureMessage,
        CancellationToken cancellationToken)
    {
        await _commitGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            if (CurrentTarget.IsElevated && !_appIsElevated)
            {
                return new InjectionOutcome(false, InjectionChannel.SendInput, InjectionPolicy.ReasonElevatedTarget);
            }

            // NOACTIVATE 面板不会抢前台；仅在异常漂移时纠正一次，不做 AttachThreadInput / SetFocus。
            if (CurrentTarget.IsValid && WindowInterop.GetForegroundWindow() != CurrentTarget.Handle)
            {
                try
                {
                    NativeMethods.SetForegroundWindow(CurrentTarget.Handle);
                }
                catch (Exception)
                {
                    // 前台锁时仍按当前前台发送，交给目标自己决定是否接受。
                }
            }

            return InputSender.SendVirtualKey(virtualKey, shift)
                ? new InjectionOutcome(true, InjectionChannel.SendInput, successMessage)
                : new InjectionOutcome(false, InjectionChannel.SendInput, failureMessage);
        }
        finally
        {
            _commitGate.Release();
        }
    }

    /// <summary>数字 / 小数点 / 空格：保持原有快通道语义。</summary>
    public Task<InjectionOutcome> SendDirectDigitAsync(int virtualKey, CancellationToken cancellationToken = default)
        => SendDirectKeyAsync(
            virtualKey,
            shift: false,
            "数字键已直接发送到目标窗口",
            "数字键发送失败（可能被目标窗口的权限级别拦截）",
            cancellationToken);

    /// <summary>英文模式字母 / 撇号 / 连字符：直接上屏，同时保留候选预览。</summary>
    public Task<InjectionOutcome> SendDirectEnglishKeyAsync(int virtualKey, bool shift, CancellationToken cancellationToken = default)
        => SendDirectKeyAsync(
            virtualKey,
            shift,
            "英文键已直接发送到目标窗口",
            "英文键发送失败（可能被目标窗口的权限级别拦截）",
            cancellationToken);

    /// <summary>
    /// 把退格 / 回车这类控制键发给呼出前的目标窗口。
    /// 控制键没有可粘贴的“文本”，即使设置里选了剪贴板上屏也必须走 SendInput。
    /// </summary>
    public async Task<InjectionOutcome> SendKeyAsync(int virtualKey, CancellationToken cancellationToken = default)
    {
        // 控制键与文本上屏共用「抢前台 + 发合成按键」的共享状态，必须走同一把串行锁。
        await _commitGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            if (CurrentTarget.IsElevated && !_appIsElevated)
            {
                return new InjectionOutcome(false, InjectionChannel.SendInput, InjectionPolicy.ReasonElevatedTarget);
            }

            RestoreTargetForeground();
            await Task.Delay(20, cancellationToken).ConfigureAwait(true);

            return InputSender.SendVirtualKey(virtualKey)
                ? new InjectionOutcome(true, InjectionChannel.SendInput, "控制键已发送到目标窗口")
                : new InjectionOutcome(false, InjectionChannel.SendInput, "控制键发送失败（可能被目标窗口的权限级别拦截）");
        }
        finally
        {
            _commitGate.Release();
        }
    }

    private async Task<InjectionOutcome> InjectWithSendInputAsync(
        string text,
        InjectionMethod method,
        InjectionPlan plan,
        CancellationToken cancellationToken)
    {
        RestoreTargetForeground();
        await Task.Delay(20, cancellationToken).ConfigureAwait(true);

        if (InputSender.SendUnicodeText(text))
        {
            return new InjectionOutcome(true, InjectionChannel.SendInput, plan.Reason);
        }

        if (method == InjectionMethod.Auto)
        {
            // SendInput 被拒绝（UIPI / 受保护进程）时自动回退剪贴板。
            var fallbackPlan = new InjectionPlan(InjectionChannel.Clipboard, InjectionPolicy.ReasonSendInputFailed);
            return await InjectWithClipboardAsync(text, fallbackPlan, cancellationToken).ConfigureAwait(true);
        }

        return new InjectionOutcome(false, InjectionChannel.SendInput, "SendInput 注入失败（可能被目标窗口的权限级别拦截）");
    }

    private async Task<InjectionOutcome> InjectWithClipboardAsync(
        string text,
        InjectionPlan plan,
        CancellationToken cancellationToken)
    {
        if (!await TrySetClipboardAsync(text, cancellationToken).ConfigureAwait(true))
        {
            return new InjectionOutcome(false, InjectionChannel.Clipboard, "剪贴板被其他程序占用，写入失败");
        }

        RestoreTargetForeground();
        await Task.Delay(30, cancellationToken).ConfigureAwait(true);

        // Ctrl+V 发送前的最终校验：这 30ms 内全局点击钩子可能触发“跟随到新输入框 /
        // 收起”，把前台窗口换掉。若前台已不是上屏目标，再抢一次，否则字会粘到别处。
        var foreground = WindowInterop.GetForegroundWindow();
        if (CurrentTarget.IsValid && foreground != CurrentTarget.Handle)
        {
            RestoreTargetForeground();
        }

        if (!InputSender.SendCtrlV())
        {
            return new InjectionOutcome(false, InjectionChannel.Clipboard, "文本已复制到剪贴板，但 Ctrl+V 发送失败，请手动粘贴");
        }

        return new InjectionOutcome(true, InjectionChannel.Clipboard, plan.Reason);
    }

    private static async Task<bool> TrySetClipboardAsync(string text, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                // 必须在 STA 线程（WPF UI 线程）调用。
                Clipboard.SetDataObject(text, copy: true);
                return true;
            }
            catch (COMException)
            {
                await Task.Delay(60, cancellationToken).ConfigureAwait(true);
            }
            catch (Exception)
            {
                return false;
            }
        }

        return false;
    }

    private void RestoreTargetForeground()
    {
        if (!CurrentTarget.IsValid)
        {
            return;
        }

        try
        {
            if (WindowInterop.GetForegroundWindow() != CurrentTarget.Handle)
            {
                // 手写板是 NOACTIVATE 窗口，正常不会走到这里；这里只是兜底。
                NativeMethods.SetForegroundWindow(CurrentTarget.Handle);
            }
        }
        catch (Exception)
        {
            // 前台锁阻止切换时忽略，SendInput 会发给当前前台窗口。
        }

        RestoreTargetFocus();
    }

    /// <summary>把焦点还给呼出前面板时正在编辑的控件（跨线程需要 AttachThreadInput）。</summary>
    private void RestoreTargetFocus()
    {
        if (_focusHandle == IntPtr.Zero || !NativeMethods.IsWindow(_focusHandle))
        {
            return;
        }

        // 焦点句柄就是顶层窗口：没拿到真正的输入子控件（Chromium / Qt 自绘常见）。
        // 强行 SetFocus 到顶层会把 Ctrl+V 引到错误位置，跳过，让按键发给系统真实焦点。
        if (_focusHandle == CurrentTarget.Handle)
        {
            return;
        }

        var targetThread = NativeMethods.GetWindowThreadProcessId(CurrentTarget.Handle, out _);
        var currentThread = NativeMethods.GetCurrentThreadId();
        var attached = targetThread != 0 && targetThread != currentThread
            && NativeMethods.AttachThreadInput(currentThread, targetThread, true);

        try
        {
            NativeMethods.SetFocus(_focusHandle);
        }
        catch (Exception)
        {
            // 目标控件销毁 / 焦点锁时保持现状，注入仍发给当前前台窗口。
        }
        finally
        {
            if (attached)
            {
                NativeMethods.AttachThreadInput(currentThread, targetThread, false);
            }
        }
    }
}
