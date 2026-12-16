using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using HandwritingIme.App.Interop;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Services;

/// <summary>呼出手写板之前的前台窗口（上屏目标）。</summary>
public sealed record TargetWindow(IntPtr Handle, string Title, bool IsElevated, string WindowClass = "", uint ProcessId = 0)
{
    public static TargetWindow None { get; } = new(IntPtr.Zero, string.Empty, false);

    public bool IsValid => Handle != IntPtr.Zero;

    public string DisplayName => IsValid
        ? $"{Title}{(IsElevated ? " [管理员]" : string.Empty)}".Trim()
        : "未记录";

    /// <summary>
    /// Java AWT（美团收银智能版等）窗口：进程内自绘文本组件，通常忽略
    /// SendInput 的 KEYEVENTF_UNICODE（VK_PACKET），但对 Ctrl+V 剪贴板粘贴正常。
    /// </summary>
    public bool IsAwtWindow => WindowClass.StartsWith("SunAwt", StringComparison.OrdinalIgnoreCase)
                               || WindowClass.Equals("java", StringComparison.OrdinalIgnoreCase);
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
    // 上屏是「写剪贴板 + 抢前台 + 发 Ctrl+V」的共享状态操作，必须串行：
    // 快速连选多个候选时会并发调用 CommitAsync，若同时改剪贴板 / 切前台，
    // Java AWT（美团收银）等目标容易因收到错乱的合成按键序列而崩溃退出。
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

    /// <summary>
    /// TSF 上屏桥接。由 App 在启动时注入；未注册 TSF 组件或目标进程没有文本服务时返回 false，
    /// 这里会自动回退到 SendInput / 剪贴板。
    /// </summary>
    public Func<uint, string, bool>? TsfCommit { get; set; }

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

        NativeMethods.GetWindowThreadProcessId(handle, out var processId);
        CurrentTarget = new TargetWindow(
            handle,
            WindowInterop.GetWindowTitle(handle),
            WindowInterop.IsProcessElevated(handle),
            WindowInterop.GetWindowClass(handle),
            processId);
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

    /// <summary>
    /// 串行入口：上屏涉及写剪贴板、切前台、发合成按键这三步共享状态操作，
    /// 多次上屏必须严格排队。并发执行会让 Java AWT / 收银类程序收到错乱的
    /// 按键序列（用户实测美团收银智能版意外退出一次），因此这里加互斥闸。
    /// </summary>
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

    private async Task<InjectionOutcome> CommitCoreAsync(string text, InjectionMethod method, CancellationToken cancellationToken = default)
    {
        // Java AWT 自绘文本组件（美团收银智能版等）通常忽略 SendInput 的
        // KEYEVENTF_UNICODE（VK_PACKET）：API 返回成功但字符不进框，自动回退因此失效。
        // 这类窗口对 Ctrl+V 正常，强制走剪贴板——仅在用户没有显式指定通道时覆盖。
        var effectiveMethod = method;
        if (method == InjectionMethod.Auto && CurrentTarget.IsAwtWindow)
        {
            effectiveMethod = InjectionMethod.Clipboard;
            ErrorLog.AppendLine($"上屏：目标为 Java AWT 窗口 cls={CurrentTarget.WindowClass}，强制剪贴板通道");
        }

        // Auto 模式优先交给 TSF：它在目标进程内部写文档，不依赖 UIA、caret、UIPI 或剪贴板。
        // 只有目标进程确实加载了我们的 TSF 组件时才会成功，否则静默回退。
        // Java AWT（美团收银智能版）不激活 Windows TSF，组件不会上报 UDP 端口，
        // 每次尝试都要白等 3×180ms 超时才回退——直接跳过，走已验证可用的剪贴板通道。
        if (method == InjectionMethod.Auto
            && !CurrentTarget.IsAwtWindow
            && CurrentTarget.ProcessId != 0
            && TsfCommit is not null
            && InjectionPolicy.IsTextInjectable(text))
        {
            try
            {
                if (TsfCommit(CurrentTarget.ProcessId, text))
                {
                    ErrorLog.AppendLine($"上屏：目标={CurrentTarget.DisplayName} 通道=TSF 成功=True");
                    return new InjectionOutcome(true, InjectionChannel.Tsf, "TSF 文本服务已写入当前文档");
                }
            }
            catch (Exception ex)
            {
                ErrorLog.AppendLine($"上屏：TSF 通道异常，回退传统通道：{ex.Message}");
            }
        }

        var plan = InjectionPolicy.Decide(new InjectionContext(
            text,
            effectiveMethod,
            CurrentTarget.IsValid,
            CurrentTarget.IsElevated,
            _appIsElevated));

        if (!plan.CanInject)
        {
            ErrorLog.AppendLine($"上屏失败（未注入）：目标={CurrentTarget.DisplayName} cls={CurrentTarget.WindowClass} 通道={plan.Channel} 原因={plan.Reason}");
            return new InjectionOutcome(false, plan.Channel, plan.Reason);
        }

        var outcome = plan.Channel == InjectionChannel.SendInput
            ? await InjectWithSendInputAsync(text, effectiveMethod, plan, cancellationToken).ConfigureAwait(true)
            : await InjectWithClipboardAsync(text, plan, cancellationToken).ConfigureAwait(true);

        ErrorLog.AppendLine($"上屏：目标={CurrentTarget.DisplayName} cls={CurrentTarget.WindowClass} 通道={outcome.Channel} 成功={outcome.Success} {outcome.Message}");
        return outcome;
    }

    /// <summary>
    /// 把退格 / 回车这类控制键发给呼出前的目标窗口。
    /// 控制键没有可粘贴的“文本”，即使设置里选了剪贴板上屏也必须走 SendInput。
    /// </summary>
    public async Task<InjectionOutcome> SendKeyAsync(int virtualKey, CancellationToken cancellationToken = default)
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

        // Java AWT（美团收银等）的焦点由 JVM 内部维护，GUIThreadInfo.hwndFocus
        // 只是 AWT 容器窗口而非真正的输入组件。对它 AttachThreadInput+SetFocus
        // 会打乱 JVM 内部焦点，Ctrl+V / 虚拟键就进不了输入框（物理键盘却正常）。
        // 面板是 NOACTIVATE，前台与目标焦点本就正确——AWT 一律跳过强制设焦点。
        if (CurrentTarget.IsAwtWindow)
        {
            return;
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
