using System.Runtime.InteropServices;

namespace HandwritingIme.App.Interop;

public sealed record MouseClickEventArgs(int X, int Y, bool IsTouch);

/// <summary>鼠标移动事件：仅用于后台预热输入区域缓存，不参与弹板判断。</summary>
public sealed record MouseMoveEventArgs(int X, int Y);

/// <summary>
/// 全局低级鼠标钩子：只在左键按下时报告屏幕坐标。
/// 用它识别「用户真的点了某个位置」，再由 UI 线程判断该位置是否是可输入框。
/// </summary>
public sealed class MouseClickHook : IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmMouseMove = 0x0200;
    private const ulong TouchSignatureMask = 0xFFFFFF00;
    private const ulong TouchSignature = 0xFF515700;

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MsllHookStruct
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    private readonly HookProc _callback;
    private IntPtr _handle;
    private bool _disposed;

    public MouseClickHook()
    {
        _callback = OnMouseEvent;
    }

    public event EventHandler<MouseClickEventArgs>? LeftButtonDown;

    /// <summary>全局左键抬起：供悬浮球 / 手写板拖拽状态兜底复位，防止拖出窗口松手后卡住。</summary>
    public event EventHandler? LeftButtonUp;

    /// <summary>鼠标移动节流后触发，供后台预热输入区域缓存。</summary>
    public event EventHandler<MouseMoveEventArgs>? Moved;

    /// <summary>安装钩子，返回是否成功；调用方据此记录诊断，避免静默失败。</summary>
    public bool Start()
    {
        if (_handle != IntPtr.Zero)
        {
            return true;
        }

        var module = GetModuleHandleW(null);
        _handle = SetWindowsHookExW(WhMouseLl, _callback, module, 0);
        if (_handle == IntPtr.Zero)
        {
            LastError = Marshal.GetLastWin32Error();
            return false;
        }

        return true;
    }

    public int LastError { get; private set; }

    private IntPtr OnMouseEvent(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && lParam != IntPtr.Zero)
        {
            var msg = wParam.ToInt64();
            if (msg == WmLButtonDown)
            {
                var data = Marshal.PtrToStructure<MsllHookStruct>(lParam);
                var extra = data.ExtraInfo.ToUInt64();
                var isTouch = (extra & TouchSignatureMask) == TouchSignature;
                LeftButtonDown?.Invoke(this, new MouseClickEventArgs(data.X, data.Y, isTouch));
            }
            else if (msg == WmLButtonUp)
            {
                LeftButtonUp?.Invoke(this, EventArgs.Empty);
            }
            else if (msg == WmMouseMove && Moved is not null)
            {
                var data = Marshal.PtrToStructure<MsllHookStruct>(lParam);
                Moved?.Invoke(this, new MouseMoveEventArgs(data.X, data.Y));
            }
        }

        return CallNextHookEx(_handle, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_handle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_handle);
            _handle = IntPtr.Zero;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hHook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hHook, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
