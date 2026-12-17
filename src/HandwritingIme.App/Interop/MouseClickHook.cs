using System.Runtime.InteropServices;

namespace HandwritingIme.App.Interop;

public sealed record MouseClickEventArgs(int X, int Y, bool IsTouch);

/// <summary>
/// 全局低级鼠标钩子：只在左键按下时报告屏幕坐标。
/// 用它识别「用户真的点了某个位置」，再由 UI 线程判断该位置是否是可输入框。
/// </summary>
public sealed class MouseClickHook : IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmLButtonDown = 0x0201;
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

    public void Start()
    {
        if (_handle != IntPtr.Zero)
        {
            return;
        }

        var module = GetModuleHandleW(null);
        _handle = SetWindowsHookExW(WhMouseLl, _callback, module, 0);
    }

    private IntPtr OnMouseEvent(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == new IntPtr(WmLButtonDown) && lParam != IntPtr.Zero)
        {
            var data = Marshal.PtrToStructure<MsllHookStruct>(lParam);
            var extra = data.ExtraInfo.ToUInt64();
            var isTouch = (extra & TouchSignatureMask) == TouchSignature;
            LeftButtonDown?.Invoke(this, new MouseClickEventArgs(data.X, data.Y, isTouch));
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
