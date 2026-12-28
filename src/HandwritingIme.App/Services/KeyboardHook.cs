using System.Runtime.InteropServices;
using System.Windows.Threading;
using HandwritingIme.App.Interop;

namespace HandwritingIme.App.Services;

public sealed class KeyboardHookEventArgs : EventArgs
{
    public int VirtualKey { get; init; }

    public bool IsKeyDown { get; init; }

    public bool Control { get; init; }

    public bool Shift { get; init; }

    /// <summary>CapsLock 是否开启（英文模式的大写状态需要）。</summary>
    public bool CapsLock { get; init; }

    public bool Alt { get; init; }

    public bool Win { get; init; }

    /// <summary>置为 true 表示吞掉该按键，不再传给目标窗口。</summary>
    public bool Handled { get; set; }
}

/// <summary>
/// 低级键盘钩子（WH_KEYBOARD_LL）。手写板是 WS_EX_NOACTIVATE 窗口，拿不到键盘焦点，
/// 因此候选选号 / 翻页 / Esc 只能通过全局钩子截获。
///
/// 设计约束（修复“键盘被占用”）：
/// 1. 是否拦截由 <see cref="Filter"/> 同步决定，过滤器必须是纯判断（不碰 UI、不做识别/注入）；
/// 2. 只有过滤器明确返回 true 的按键才返回 1 吞掉，其余一律 CallNextHookEx；
/// 3. 业务处理通过 <see cref="KeyEvent"/> 异步抛回 UI 线程，避免在钩子回调里做重活导致
///    系统超时（LowLevelHooksTimeout）后静默摘钩；
/// 4. 面板隐藏时必须调用 <see cref="Stop"/> 立即卸载。
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    private readonly NativeMethods.LowLevelKeyboardProc _proc;
    private readonly Dispatcher _dispatcher;
    private IntPtr _hook;
    private bool _disposed;

    public KeyboardHook(Dispatcher? dispatcher = null)
    {
        // 必须保持委托实例引用，否则会被 GC 回收导致崩溃。
        _proc = HookCallback;
        _dispatcher = dispatcher ?? Dispatcher.CurrentDispatcher;
    }

    /// <summary>同步放行规则：返回 true 表示本输入法消费该键。</summary>
    public Func<KeyboardHookEventArgs, bool>? Filter { get; set; }

    /// <summary>被消费按键的业务处理（已在 UI 线程、异步于钩子回调）。</summary>
    public event EventHandler<KeyboardHookEventArgs>? KeyEvent;

    public bool IsRunning => _hook != IntPtr.Zero;

    public bool Start()
    {
        if (_disposed || _hook != IntPtr.Zero)
        {
            return _hook != IntPtr.Zero;
        }

        try
        {
            var module = NativeMethods.GetModuleHandle(null);
            _hook = NativeMethods.SetWindowsHookEx(NativeMethods.WhKeyboardLl, _proc, module, 0);
            return _hook != IntPtr.Zero;
        }
        catch (Exception)
        {
            _hook = IntPtr.Zero;
            return false;
        }
    }

    public void Stop()
    {
        if (_hook == IntPtr.Zero)
        {
            return;
        }

        try
        {
            NativeMethods.UnhookWindowsHookEx(_hook);
        }
        catch (Exception)
        {
            // 忽略卸载失败。
        }

        _hook = IntPtr.Zero;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
        {
            return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        try
        {
            var message = (int)wParam;
            var isKeyDown = message is NativeMethods.WmKeyDown or NativeMethods.WmSysKeyDown;
            var isKeyUp = message is NativeMethods.WmKeyUp or NativeMethods.WmSysKeyUp;

            if ((isKeyDown || isKeyUp) && Filter is not null)
            {
                var info = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);

                // 本程序 SendInput 上屏发出的按键会回环到低级键盘钩子：若不排除，
                // 数字 / 空格 / 退格等合成键可能被 KeyboardHookPolicy 误判为候选选号、
                // 首选上屏或编码退格，造成重复输入。用 dwExtraInfo 私有标记精确放行，
                // 不影响其它程序注入的按键，也不吞键。
                if (info.dwExtraInfo == InputSender.SelfInjectedTag)
                {
                    return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
                }

                var args = new KeyboardHookEventArgs
                {
                    VirtualKey = (int)info.vkCode,
                    IsKeyDown = isKeyDown,
                    Control = IsPressed(NativeMethods.VkControl),
                    Shift = IsPressed(0x10),
                    Alt = IsPressed(0x12),
                    Win = IsPressed(0x5B) || IsPressed(0x5C),
                    CapsLock = IsCapsLockOn(),
                };

                // 只在按下时可能吞键；抬起一律放行，避免目标窗口卡键。
                if (isKeyDown && Filter(args))
                {
                    PostToUi(args);
                    return new IntPtr(1);
                }
            }
        }
        catch (Exception)
        {
            // 钩子回调中绝不能抛异常，否则系统会卸载钩子。
        }

        return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    /// <summary>把业务处理异步排到 UI 线程，钩子回调立即返回。</summary>
    private void PostToUi(KeyboardHookEventArgs args)
    {
        if (KeyEvent is null)
        {
            return;
        }

        try
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                try
                {
                    KeyEvent?.Invoke(this, args);
                }
                catch (Exception)
                {
                    // 业务异常不影响后续输入。
                }
            }));
        }
        catch (Exception)
        {
            // 调度器已关闭（退出中）时忽略。
        }
    }

    private static bool IsPressed(int virtualKey)
    {
        try
        {
            return (NativeMethods.GetAsyncKeyState(virtualKey) & 0x8000) != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsCapsLockOn()
    {
        try
        {
            return Console.CapsLock;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        KeyEvent = null;
        Filter = null;
        Stop();
    }
}
