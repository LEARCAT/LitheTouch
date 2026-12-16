using System.Runtime.InteropServices;
using System.Text;

namespace InputProbe;

internal static class Native
{
    public const int WhMouseLl = 14;
    public const int WmLButtonDown = 0x0201;
    public const uint WmGetDlgCode = 0x0087;
    public const int GwlExStyle = -20;
    public const uint GuiCaretBlinking = 0x0001;

    public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct GUITHREADINFO
    {
        public int cbSize;
        public uint flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public RECT rcCaret;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [DllImport("user32.dll")] public static extern IntPtr SetWindowsHookExW(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandleW(string? lpModuleName);
    [DllImport("user32.dll")] public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] public static extern IntPtr DispatchMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgti);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT Point);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] public static extern int GetWindowLongW(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);
    [DllImport("imm32.dll")] public static extern IntPtr ImmGetContext(IntPtr hWnd);
    [DllImport("imm32.dll")] public static extern bool ImmGetOpenStatus(IntPtr hIMC);
    [DllImport("imm32.dll")] public static extern int ImmGetConversionStatus(IntPtr hIMC, out int lpfConversion, out int lpfSentence);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
}

internal static class Program
{
    private static readonly string LogPath = @"E:\LitheTouch\artifacts\input-probe.log";
    private static readonly object LogLock = new();
    private static Native.HookProc? _hookProc;
    private static IntPtr _hook;
    private static int _generation;

    private static void Log(string msg)
    {
        lock (LogLock)
        {
            var dir = Path.GetDirectoryName(LogPath);
            if (dir is not null) Directory.CreateDirectory(dir);
            File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss.fff}] {msg}\n");
        }
    }

    private static string Cls(IntPtr h)
    {
        if (h == IntPtr.Zero) return "null";
        var sb = new StringBuilder(256);
        int n = Native.GetClassNameW(h, sb, sb.Capacity);
        return n > 0 ? sb.ToString() : "?";
    }

    private static string Proc(uint pid)
    {
        if (pid == 0) return "?";
        try { return System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; }
        catch { return "gone"; }
    }

    private static IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == (IntPtr)Native.WmLButtonDown)
        {
            var data = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
            var x = data.pt.X;
            var y = data.pt.Y;
            var gen = ++_generation;
            Log($"=== CLICK {x},{y} gen={gen} ===");
            // 四个时间点采样：点击瞬间、80ms、300ms、1000ms
            Sample(gen, "t0", x, y);
            _ = SampleLater(gen, "t80", 80, x, y);
            _ = SampleLater(gen, "t300", 300, x, y);
            _ = SampleLater(gen, "t1000", 1000, x, y);
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private static async Task SampleLater(int gen, string tag, int delay, int x, int y)
    {
        await Task.Delay(delay).ConfigureAwait(false);
        if (gen != _generation) return; // 被新点击取代
        Sample(gen, tag, x, y);
    }

    private static void Sample(int gen, string tag, int x, int y)
    {
        try
        {
            var fg = Native.GetForegroundWindow();
            Native.GetWindowThreadProcessId(fg, out var fgPid);
            var gti = new Native.GUITHREADINFO { cbSize = Marshal.SizeOf<Native.GUITHREADINFO>() };
            var gotGti = Native.GetGUIThreadInfo(0, ref gti);
            Native.GetWindowThreadProcessId(gti.hwndFocus, out var focusPid);
            var clickHwnd = Native.WindowFromPoint(new Native.POINT { X = x, Y = y });
            Native.GetWindowThreadProcessId(clickHwnd, out var clickPid);

            // 关键信号：焦点窗口 / 插入符窗口关联的输入法上下文
            var himcFocus = Native.ImmGetContext(gti.hwndFocus);
            var himcCaret = Native.ImmGetContext(gti.hwndCaret);
            var himcClick = Native.ImmGetContext(clickHwnd);
            bool imeOpen = false;
            int conv = 0, sent = 0;
            if (himcFocus != IntPtr.Zero)
            {
                imeOpen = Native.ImmGetOpenStatus(himcFocus);
                try { Native.ImmGetConversionStatus(himcFocus, out conv, out sent); } catch { }
            }

            // WM_GETDLGCODE：焦点窗口是否声明接收字符
            IntPtr dlgResult = IntPtr.Zero;
            var dlg = Native.SendMessageTimeoutW(gti.hwndFocus, Native.WmGetDlgCode, IntPtr.Zero, IntPtr.Zero,
                0x0002, 300, out dlgResult); // SMTO_ABORTIFHUNG

            var exStyle = gti.hwndFocus != IntPtr.Zero ? Native.GetWindowLongW(gti.hwndFocus, Native.GwlExStyle) : 0;
            var caretVisible = (gti.flags & Native.GuiCaretBlinking) != 0;

            Log($"{tag} fg=[{Cls(fg)} pid={fgPid}:{Proc(fgPid)}] " +
                $"focus=[{Cls(gti.hwndFocus)} pid={focusPid}:{Proc(focusPid)}] " +
                $"caret=[{Cls(gti.hwndCaret)} vis={caretVisible} r=({gti.rcCaret.Left},{gti.rcCaret.Top},{gti.rcCaret.Right},{gti.rcCaret.Bottom})] " +
                $"click=[{Cls(clickHwnd)} pid={clickPid}:{Proc(clickPid)}] " +
                $"gotGti={gotGti} " +
                $"IMC focus={himcFocus.ToInt64():X} caret={himcCaret.ToInt64():X} click={himcClick.ToInt64():X} " +
                $"imeOpen={imeOpen} conv={conv:X} sent={sent:X} " +
                $"dlg={(dlg != IntPtr.Zero ? dlgResult.ToInt64().ToString("X") : "timeout")} exStyle={exStyle:X8}");
        }
        catch (Exception ex)
        {
            Log($"{tag} EXCEPTION {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static int Main()
    {
        Log("PROBE START");
        _hookProc = HookProc;
        var module = Native.GetModuleHandleW(null);
        _hook = Native.SetWindowsHookExW(Native.WhMouseLl, _hookProc, module, 0);
        Log($"HOOK installed={(_hook != IntPtr.Zero ? "YES" : "NO")}");

        while (true)
        {
            var ret = Native.GetMessage(out var msg, IntPtr.Zero, 0, 0);
            if (ret <= 0) break;
            Native.TranslateMessage(ref msg);
            Native.DispatchMessage(ref msg);
        }

        Native.UnhookWindowsHookEx(_hook);
        Log("PROBE END");
        return 0;
    }
}
