using System.Runtime.InteropServices;
using System.Windows.Interop;
using HandwritingIme.App.Interop;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Services;

/// <summary>热键注册结果。</summary>
public readonly record struct HotkeyRegistrationResult(bool Success, string Message);

/// <summary>
/// 全局热键（RegisterHotKey）。用一个隐藏的 message-only 窗口接收 WM_HOTKEY，
/// 与手写板窗口解耦，改热键时不需要重建窗口。
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private const int HotkeyId = 0x4849; // 'HI'

    private readonly HwndSource _source;
    private HotkeyGesture? _current;
    private bool _disposed;

    public HotkeyService()
    {
        var parameters = new HwndSourceParameters("HandwritingIme.HotkeySink")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0,
            ExtendedWindowStyle = 0,
            ParentWindow = NativeMethods.HwndMessage,
        };

        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
    }

    public event EventHandler? HotkeyPressed;

    public HotkeyGesture? Current => _current;

    /// <summary>注册（或替换）热键。失败时返回具体原因，方便设置界面提示冲突。</summary>
    public HotkeyRegistrationResult Register(HotkeyGesture gesture)
    {
        NmCompat.ThrowIfNull(gesture);

        if (_current is not null && HotkeyParser.AreEquivalent(_current, gesture))
        {
            return new HotkeyRegistrationResult(true, $"热键未变化：{gesture}");
        }

        var previous = _current;
        UnregisterCore();

        if (TryRegisterCore(gesture))
        {
            _current = gesture;
            return new HotkeyRegistrationResult(true, $"已注册热键 {gesture}");
        }

        var error = Marshal.GetLastWin32Error();

        // 尝试恢复旧热键，避免设置失败后应用失去呼出能力。
        if (previous is not null && TryRegisterCore(previous))
        {
            _current = previous;
        }

        var message = error == NativeMethods.ErrorHotkeyAlreadyRegistered
            ? $"热键 {gesture} 已被其他程序占用，请换一个组合键"
            : $"注册热键 {gesture} 失败（Win32 错误码 {error}）";

        return new HotkeyRegistrationResult(false, message);
    }

    public void Unregister()
    {
        UnregisterCore();
        _current = null;
    }

    private bool TryRegisterCore(HotkeyGesture gesture)
    {
        var modifiers = (uint)gesture.Modifiers | NativeMethods.ModNoRepeat;
        return NativeMethods.RegisterHotKey(_source.Handle, HotkeyId, modifiers, (uint)gesture.VirtualKey);
    }

    private void UnregisterCore()
    {
        try
        {
            NativeMethods.UnregisterHotKey(_source.Handle, HotkeyId);
        }
        catch (Exception)
        {
            // 句柄已销毁时忽略。
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            HotkeyPressed?.Invoke(this, EventArgs.Empty);
            handled = true;
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        UnregisterCore();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}
