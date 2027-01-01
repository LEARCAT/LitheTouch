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
    // 对 Java AWT（美团收银）目标，两次合成按键之间保留最小间隔：JVM 处理一次
    // Ctrl+V / 控制键需要时间，连打过紧会让按键在目标消息队列里积压、错乱。
    private long _lastAwtInjectTicks;
    private const int AwtMinInjectIntervalMs = 80;

    // 读回仅用于抽样诊断，结果不改道：32 次上屏抽样 1 次，单次超时 30ms。
    private const int ReadBackSampleRate = 32;
    private const uint ReadBackTimeoutMs = 30;
    private int _readBackSample;

    // 全局点击钩子记录的最近一次「点击外部窗口」时刻与进程。
    // 只有点击命中当前上屏目标进程时才存在前台切换竞态；点桌面 / 任务栏等
    // 无关窗口后立即点面板上屏，前台本就稳定，不该白等 10~15ms。
    private const int PointerRaceWindowMs = 120;
    private static long _lastClickTicks;
    private static uint _lastClickPid;

    /// <summary>全局鼠标钩子记录最近一次点击外部窗口的时刻与进程。</summary>
    public static void NotifyPointerClick(uint clickPid)
    {
        Volatile.Write(ref _lastClickPid, clickPid);
        Volatile.Write(ref _lastClickTicks, NmCompat.TickCount64);
    }

    /// <summary>仅当近期点过「当前上屏目标进程」时才存在前台稳定竞态。</summary>
    private bool HasRecentPointerActivity()
    {
        var last = Volatile.Read(ref _lastClickTicks);
        if (last == 0 || NmCompat.TickCount64 - last >= PointerRaceWindowMs)
        {
            return false;
        }

        var clickPid = Volatile.Read(ref _lastClickPid);
        return clickPid == 0 || clickPid == CurrentTarget.ProcessId;
    }

    /// <summary>是否存在未稳定的前台切换（近期点击了上屏目标进程，或前台被别的窗口抢走）。</summary>
    private bool NeedsForegroundStabilization(IntPtr foreground)
    {
        return HasRecentPointerActivity()
               || (CurrentTarget.IsValid && foreground != CurrentTarget.Handle);
    }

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

    /// <summary>
    /// Java AWT 目标的最小注入间隔。文本 / 控制键都走串行锁，但两次合成按键仍需留喘息：
    /// 快速连打时若间隔为 0，美团收银的 JVM 消息队列会积压出乱序，最终崩溃退出。
    /// 非 AWT 目标不节流，保持输入法该有的跟手度。
    /// </summary>
    private async Task ThrottleForAwtAsync(CancellationToken cancellationToken)
    {
        if (!CurrentTarget.IsAwtWindow)
        {
            return;
        }

        var now = NmCompat.TickCount64;
        var elapsed = now - _lastAwtInjectTicks;
        if (_lastAwtInjectTicks != 0 && elapsed < AwtMinInjectIntervalMs)
        {
            await Task.Delay(AwtMinInjectIntervalMs - (int)elapsed, cancellationToken).ConfigureAwait(true);
        }

        _lastAwtInjectTicks = NmCompat.TickCount64;
    }

    private async Task<InjectionOutcome> CommitCoreAsync(string text, InjectionMethod method, CancellationToken cancellationToken = default)
    {
        // 通道策略：Auto 一律走剪贴板（Ctrl+V 是 Qt / Chromium / AWT / 标准控件都支持的
        // 通用协议，和多文输入法一致）。SendInput 的 VK_PACKET 对自绘输入框会“假成功”，
        // 不再作为自动首选；只有用户在设置里显式指定时才走。
        // TSF 组件需要用户手动添加为系统输入法才会激活，绝大多数用户不会这么做，
        // 每次尝试都要白等 3×180ms 超时——Auto 不再尝试，避免无谓卡顿。
        var effectiveMethod = method;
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

        await ThrottleForAwtAsync(cancellationToken).ConfigureAwait(true);

        var outcome = plan.Channel == InjectionChannel.SendInput
            ? await InjectWithSendInputAsync(text, effectiveMethod, plan, cancellationToken).ConfigureAwait(true)
            // Auto 模式下允许在剪贴板被远程同步代理改写时回退 SendInput Unicode 注入；
            // Java AWT 目标忽略 VK_PACKET，且已有专门的注入节流保护，不参与此回退。
            : await InjectWithClipboardAsync(
                text,
                plan,
                allowUnicodeFallback: effectiveMethod == InjectionMethod.Auto && !CurrentTarget.IsAwtWindow,
                cancellationToken).ConfigureAwait(true);

        // 读回仅作日志观测，不改道：自绘控件（微信 Qt）读回极不可靠，之前读到非空但
        // 不含注入文字时自动改道，会在面板已被收起的情况下再注入一次，造成重复字 / 时序
        // 混乱。上屏可靠性由“剪贴板优先”本身保证，读回只记录命中与否供排查。
        // Java AWT（美团收银）读回要跨进程发 WM_GETTEXT，快速连打时与 UIA 查询叠加会
        // 压垮其 Access Bridge，AWT 目标一律跳过读回观测。
        //
        // 实测两次 WM_GETTEXT 在目标正常时要 31ms、目标繁忙时最坏 125ms，而结果完全不参与
        // 上屏决策；改为 1/32 抽样并把单次超时从 120ms 降到 30ms，保留诊断能力同时
        // 消除每字固定开销与偶发卡顿尖峰。
        if (outcome.Success && !CurrentTarget.IsAwtWindow
            && (Interlocked.Increment(ref _readBackSample) % ReadBackSampleRate) == 1)
        {
            var verified = VerifyByReadBack(text, ReadBackTimeoutMs);
            ErrorLog.AppendLine($"上屏读回观测：命中={verified?.ToString() ?? "不可读"} 通道={outcome.Channel} 目标={CurrentTarget.DisplayName}");
        }

        ErrorLog.AppendLine($"上屏：目标={CurrentTarget.DisplayName} cls={CurrentTarget.WindowClass} 通道={outcome.Channel} 成功={outcome.Success} {outcome.Message}");
        return outcome;
    }

    /// <summary>
    /// 读回观测：读取目标输入框文本，判断是否包含刚注入的文字。
    /// 返回 null 表示无法读回（自绘控件），true/false 为可读控件的命中结果。
    /// </summary>
    private bool? VerifyByReadBack(string injectedText, uint timeoutMs)
    {
        // 只用真正有焦点的输入框句柄；顶层窗口（Qt 自绘）通常不带文本，读回自然落空。
        var focus = _focusHandle != IntPtr.Zero && NativeMethods.IsWindow(_focusHandle)
            ? _focusHandle
            : CurrentTarget.Handle;
        var current = NativeMethods.TryReadWindowText(focus, timeoutMs);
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
        // 控制键（退格 / 回车）与文本上屏共用「抢前台 + 发合成按键」的共享状态，
        // 必须与 CommitAsync 走同一把串行锁，否则快速连按时两类按键交错发往目标，
        // Java AWT（美团收银）等程序会收到错乱序列而崩溃。
        await _commitGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            if (CurrentTarget.IsElevated && !_appIsElevated)
            {
                return new InjectionOutcome(false, InjectionChannel.SendInput, InjectionPolicy.ReasonElevatedTarget);
            }

            await ThrottleForAwtAsync(cancellationToken).ConfigureAwait(true);
            RestoreTargetForeground();
            if (NeedsForegroundStabilization(WindowInterop.GetForegroundWindow()))
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(true);
            }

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
        if (NeedsForegroundStabilization(WindowInterop.GetForegroundWindow()))
        {
            await Task.Delay(10, cancellationToken).ConfigureAwait(true);
        }

        if (InputSender.SendUnicodeText(text))
        {
            return new InjectionOutcome(true, InjectionChannel.SendInput, plan.Reason);
        }

        if (method == InjectionMethod.Auto)
        {
            // SendInput 被拒绝（UIPI / 受保护进程）时自动回退剪贴板。
            // 不再允许剪贴板再回退 SendInput，避免两条通道互相弹跳。
            var fallbackPlan = new InjectionPlan(InjectionChannel.Clipboard, InjectionPolicy.ReasonSendInputFailed);
            return await InjectWithClipboardAsync(text, fallbackPlan, allowUnicodeFallback: false, cancellationToken).ConfigureAwait(true);
        }

        return new InjectionOutcome(false, InjectionChannel.SendInput, "SendInput 注入失败（可能被目标窗口的权限级别拦截）");
    }

    private async Task<InjectionOutcome> InjectWithClipboardAsync(
        string text,
        InjectionPlan plan,
        bool allowUnicodeFallback,
        CancellationToken cancellationToken)
    {
        if (!await TrySetClipboardAsync(text, cancellationToken).ConfigureAwait(true))
        {
            return new InjectionOutcome(false, InjectionChannel.Clipboard, "剪贴板被其他程序占用，写入失败");
        }

        // 只对含中文等非 ASCII 文本做读回校验：Linux 向日葵的跨设备剪贴板同步会在
        // UTF-8 ↔ UTF-16 转换或反向回写时覆盖刚写入的剪贴板，Ctrl+V 便粘不出汉字。
        // 一旦读回内容不一致，就不再发 Ctrl+V，直接回退 SendInput 注入 Unicode。
        var guardClipboard = allowUnicodeFallback && ClipboardGuard.NeedsVerification(text);
        if (guardClipboard && !IsClipboardIntact(text))
        {
            return await FallbackToUnicodeAsync(text, cancellationToken).ConfigureAwait(true);
        }

        RestoreTargetForeground();

        // Ctrl+V 发送前的最终校验：全局点击钩子可能触发“跟随到新输入框 / 收起”，
        // 把前台窗口换掉。若前台已不是上屏目标，再抢一次，否则字会粘到别处。
        // 面板是 NOACTIVATE 窗口，正常前台本就是上屏目标且近期无点击，此时无需固定等待
        // 15ms（实测 Task.Delay(15) 平均耗时 20.3ms，是每字黏滞感的固定开销）；
        // 仅在发生前台纠正或近期有点击竞态时才等待前台稳定。
        var foreground = WindowInterop.GetForegroundWindow();
        if (NeedsForegroundStabilization(foreground))
        {
            await Task.Delay(15, cancellationToken).ConfigureAwait(true);
            foreground = WindowInterop.GetForegroundWindow();
        }

        // 不再做 UIA FocusedElement 诊断与逐次日志写盘：它们是每次上屏都叠加的
        // 跨进程 accessibility 访问 + 同步 IO，是连续打字明显变慢的主要来源。
        if (CurrentTarget.IsValid && foreground != CurrentTarget.Handle)
        {
            var foregroundCls = WindowInterop.GetWindowClass(foreground);
            ErrorLog.AppendLine(
                $"上屏前台漂移：目标=({CurrentTarget.DisplayName})h={CurrentTarget.Handle} " +
                $"前台h={foreground} cls={foregroundCls} 记录焦点h={_focusHandle}，发送前纠正");
            RestoreTargetForeground();
        }

        // 前台恢复 / 稳定等待期间同步代理可能延迟回写，发送 Ctrl+V 前再确认一次。
        if (guardClipboard && !IsClipboardIntact(text))
        {
            return await FallbackToUnicodeAsync(text, cancellationToken).ConfigureAwait(true);
        }

        if (!InputSender.SendCtrlV())
        {
            return new InjectionOutcome(false, InjectionChannel.Clipboard, "文本已复制到剪贴板，但 Ctrl+V 发送失败，请手动粘贴");
        }

        return new InjectionOutcome(true, InjectionChannel.Clipboard, plan.Reason);
    }

    /// <summary>读回剪贴板并与期望文本比对；读回被锁等异常时保守放行，不做无依据改道。</summary>
    private static bool IsClipboardIntact(string expected)
    {
        try
        {
            return ClipboardGuard.IsIntact(expected, Clipboard.GetText());
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>剪贴板被远程同步代理改写后的兜底：绕开剪贴板，直接注入 Unicode 字符。</summary>
    private async Task<InjectionOutcome> FallbackToUnicodeAsync(string text, CancellationToken cancellationToken)
    {
        RestoreTargetForeground();
        if (NeedsForegroundStabilization(WindowInterop.GetForegroundWindow()))
        {
            await Task.Delay(15, cancellationToken).ConfigureAwait(true);
        }

        ErrorLog.AppendLine($"上屏剪贴板校验失败：内容被其他程序改写，回退 SendInput 目标={CurrentTarget.DisplayName} 长度={text.Length}");
        if (InputSender.SendUnicodeText(text))
        {
            return new InjectionOutcome(true, InjectionChannel.SendInput, InjectionPolicy.ReasonClipboardHijacked);
        }

        return new InjectionOutcome(false, InjectionChannel.SendInput, "剪贴板内容被远程同步程序改写，SendInput 回退也失败");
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

        // 焦点句柄就是顶层窗口：说明没拿到真正的输入子控件（Chromium / Qt 自绘窗口
        // 的常见情况）。此时强行 SetFocus 到顶层窗口会把 Ctrl+V 引到错误位置——
        // 实测 WorkBuddy 里文字粘到桌面。跳过强制设焦点，让合成按键发给系统真实焦点。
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
