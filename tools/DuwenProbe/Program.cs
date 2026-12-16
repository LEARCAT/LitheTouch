using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace DuwenProbe;

/// <summary>
/// 行为观测器：不逆向任何软件，只记录"点击输入框 -> 面板弹出"期间系统里真实发生的事。
///
/// 记录四条时间线，全部对齐到同一个毫秒时钟：
///   1. 鼠标左键点击（WH_MOUSE_LL）
///   2. 窗口创建 / 显示 / 前台切换（SetWinEventHook）—— 捕获"弹板窗口何时出现、属于哪个进程/类名"
///   3. UIA 焦点变化（AutomationFocusChanged）
///   4. 当前系统输入法状态（每 2 秒采样一次：GetKeyboardLayout + 前台窗口）
///
/// 用法：启动后去操作多文（点输入框），完成后回到控制台按 Ctrl+C 或输入 q 回车。
/// 日志写到 artifacts/duwen-probe.log 以及控制台。
/// </summary>
internal static class Native
{
    public const int WH_MOUSE_LL = 14;
    public const int WM_LBUTTONDOWN = 0x0201;
    public const int WM_LBUTTONUP = 0x0202;

    // WinEvent 常量
    public const uint EVENT_OBJECT_CREATE = 0x8000;
    public const uint EVENT_OBJECT_SHOW = 0x8002;
    public const uint EVENT_OBJECT_HIDE = 0x8003;
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint EVENT_OBJECT_FOCUS = 0x8005;
    public const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    public const uint GA_ROOT = 2;

    // 系统光标常量：IDC_ARROW / IDC_IBEAM 用于比对点击瞬间的光标形状。
    public const int IDC_ARROW = 32512;
    public const int IDC_IBEAM = 32513;
    public const int CURSOR_SHOWING = 0x00000001;

    public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
    public delegate void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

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
    public struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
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

    [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookExW(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandleW(string lpModuleName);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] public static extern IntPtr DispatchMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] public static extern bool PostThreadMessage(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern void PostQuitMessage(int nExitCode);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT Point);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextLengthW(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr GetKeyboardLayout(uint idThread);
    [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventProc lpfnWinEventProc, uint idProcess, uint idThread, uint dwflags);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hWinEventHook);
    [DllImport("user32.dll")] public static extern bool GetCursorInfo(ref CURSORINFO pci);
    [DllImport("user32.dll")] public static extern IntPtr LoadCursor(IntPtr hInstance, int lpCursorName);
}

internal static class Program
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly object LogLock = new();
    private static string _logPath;
    private static Native.HookProc _mouseProc;
    private static IntPtr _mouseHook;
    private static Native.WinEventProc _winEventProc;
    private static IntPtr _eventHook;
    private static AutomationFocusChangedEventHandler _focusHandler;
    private static volatile bool _running = true;
    private static uint _mainThreadId;
    private static int _clickSeq;
    private static long _lastClickMs = -1;
    private static IntPtr _hArrow = IntPtr.Zero;
    private static IntPtr _hIBeam = IntPtr.Zero;

    // 只关心"顶层"窗口的创建/显示，过滤掉海量子控件噪音；但前台切换和焦点事件全记。
    private static string Cls(IntPtr h)
    {
        if (h == IntPtr.Zero) return "null";
        var sb = new StringBuilder(256);
        var n = Native.GetClassNameW(h, sb, sb.Capacity);
        return n > 0 ? sb.ToString() : "?";
    }

    private static string Title(IntPtr h)
    {
        if (h == IntPtr.Zero) return "";
        var len = Native.GetWindowTextLengthW(h);
        if (len <= 0) return "";
        var sb = new StringBuilder(len + 2);
        Native.GetWindowTextW(h, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string Proc(uint pid)
    {
        if (pid == 0) return "?";
        try { return System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; }
        catch { return "gone"; }
    }

    private static string Rect(IntPtr h)
    {
        if (!Native.GetWindowRect(h, out var r)) return "norect";
        return $"({r.Left},{r.Top},{r.Right},{r.Bottom}) {r.Right - r.Left}x{r.Bottom - r.Top}";
    }

    // 返回点击瞬间的光标形状描述：IBEAM / ARROW / CUSTOM:hxxx / HIDDEN / FAIL
    private static string CursorAtClick()
    {
        try
        {
            var ci = new Native.CURSORINFO { cbSize = Marshal.SizeOf<Native.CURSORINFO>() };
            if (!Native.GetCursorInfo(ref ci)) return "FAIL";
            if ((ci.flags & Native.CURSOR_SHOWING) == 0) return "HIDDEN";
            var h = ci.hCursor;
            if (h == _hIBeam || h == Native.LoadCursor(IntPtr.Zero, Native.IDC_IBEAM)) return "IBEAM";
            if (h == _hArrow || h == Native.LoadCursor(IntPtr.Zero, Native.IDC_ARROW)) return "ARROW";
            return $"CUSTOM:{h.ToInt64():X}";
        }
        catch { return "ERR"; }
    }

    private static void Log(string tag, string msg)
    {
        var ms = Clock.ElapsedMilliseconds;
        var clickDelta = _lastClickMs >= 0 ? $" Δclick=+{ms - _lastClickMs}ms" : "";
        var line = $"[{ms,7}ms] {tag,-14}{clickDelta} | {msg}";
        lock (LogLock)
        {
            try { File.AppendAllText(_logPath, line + "\n", Encoding.UTF8); } catch { }
            Console.WriteLine(line);
        }
    }

    private static IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == (IntPtr)Native.WM_LBUTTONDOWN)
        {
            var data = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
            var x = data.pt.X;
            var y = data.pt.Y;
            _lastClickMs = Clock.ElapsedMilliseconds;
            var seq = ++_clickSeq;
            var hit = Native.WindowFromPoint(new Native.POINT { X = x, Y = y });
            Native.GetWindowThreadProcessId(hit, out var hitPid);
            var root = Native.GetAncestor(hit, Native.GA_ROOT);
            var hkl = Native.GetKeyboardLayout(0).ToInt64() & 0xFFFF;
            var cur = CursorAtClick();
            Log("CLICK", $"#{seq} ({x},{y}) hit=[{Cls(hit)} pid={hitPid}:{Proc(hitPid)} root={Cls(root)}] hkl={hkl:X4} cur={cur}");
        }
        return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private static string EventName(uint e) => e switch
    {
        Native.EVENT_OBJECT_CREATE => "WIN_CREATE",
        Native.EVENT_OBJECT_SHOW => "WIN_SHOW",
        Native.EVENT_OBJECT_HIDE => "WIN_HIDE",
        Native.EVENT_SYSTEM_FOREGROUND => "FOREGROUND",
        Native.EVENT_OBJECT_FOCUS => "OBJ_FOCUS",
        _ => $"EVT_{e:X}"
    };

    private static void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (hwnd == IntPtr.Zero) return;

        // 前台切换窗口：全记
        if (eventType == Native.EVENT_SYSTEM_FOREGROUND)
        {
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            Log(EventName(eventType), $"hwnd={hwnd.ToInt64():X} [{Cls(hwnd)} pid={pid}:{Proc(pid)}] title=\"{Title(hwnd)}\" vis={Native.IsWindowVisible(hwnd)} {Rect(hwnd)}");
            return;
        }

        // 窗口创建/显示/隐藏：
        //   CREATE 子窗口海量噪音，只对顶层记录；
        //   SHOW/HIDE 全记（这是"软键盘弹起/收起"的关键信号），并标注 TOP/child，
        //   以便区分美团是独立弹窗(TOP)还是内嵌自绘(child)。
        if (eventType == Native.EVENT_OBJECT_CREATE || eventType == Native.EVENT_OBJECT_SHOW || eventType == Native.EVENT_OBJECT_HIDE)
        {
            var root = Native.GetAncestor(hwnd, Native.GA_ROOT);
            var isTop = root == hwnd;
            if (eventType == Native.EVENT_OBJECT_CREATE && !isTop) return;
            if (eventType != Native.EVENT_OBJECT_HIDE && !Native.IsWindowVisible(hwnd)) return;
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            var title = Title(hwnd);
            Log(EventName(eventType), $"hwnd={hwnd.ToInt64():X} [{(isTop ? "TOP" : "child")} {Cls(hwnd)} pid={pid}:{Proc(pid)}] title=\"{title}\" vis={Native.IsWindowVisible(hwnd)} {Rect(hwnd)}");
            return;
        }

        // 对象焦点：只记顶层窗口本身的焦点，减少噪音
        if (eventType == Native.EVENT_OBJECT_FOCUS)
        {
            var root = Native.GetAncestor(hwnd, Native.GA_ROOT);
            if (root != hwnd) return;
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            Log(EventName(eventType), $"hwnd={hwnd.ToInt64():X} [{Cls(hwnd)} pid={pid}:{Proc(pid)}]".Replace(")}", ")"));
            return;
        }
    }

    private static string UiaType(AutomationElement el)
    {
        try { return el.Current.ControlType?.ProgrammaticName ?? "?"; } catch { return "?"; }
    }

    private static void OnUiaFocus(object sender, AutomationFocusChangedEventArgs e)
    {
        try
        {
            var el = AutomationElement.FocusedElement;
            if (el == null) return;
            var c = el.Current;
            var r = c.BoundingRectangle;
            Log("UIA_FOCUS", $"type={UiaType(el)} pid={c.ProcessId}:{Proc((uint)c.ProcessId)} name=\"{Trunc(c.Name, 40)}\" rect=({r.X},{r.Y},{r.Width}x{r.Height})");
        }
        catch { }
    }

    private static string Trunc(string s, int n)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Length <= n ? s : s.Substring(0, n) + "…";
    }

    [STAThread]
    private static int Main(string[] args)
    {
        _mainThreadId = Native.GetCurrentThreadId();
        var dir = @"E:\LitheTouch\artifacts";
        Directory.CreateDirectory(dir);
        _logPath = Path.Combine(dir, "duwen-probe.log");
        File.WriteAllText(_logPath, $"=== DuwenProbe 启动 {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} ===\n", Encoding.UTF8);

        Console.WriteLine("=== 弹板/软键盘行为观测器 ===");
        Console.WriteLine("场景A(多文)：打开多文，在微信/WorkBuddy 输入框点几下。");
        Console.WriteLine("场景B(美团)：打开美团收银智能版 -> 打开它自带的内部软键盘 -> 在输入框点几下。");
        Console.WriteLine("观测器记录：点击时刻+光标形状(cur=IBEAM/ARROW/CUSTOM) / 窗口显示隐藏(含TOP/child) / UIA焦点 / 输入法状态，全部毫秒对齐。");
        Console.WriteLine($"日志：{_logPath}");
        Console.WriteLine("完成操作后回到此窗口输入 q 回车结束（或直接关窗口）。");
        Console.WriteLine("========================================\n");

        // 0. 预加载系统光标句柄（点击钩子里直接比对，避免每次 LoadCursor）
        _hArrow = Native.LoadCursor(IntPtr.Zero, Native.IDC_ARROW);
        _hIBeam = Native.LoadCursor(IntPtr.Zero, Native.IDC_IBEAM);

        // 1. 鼠标钩子
        _mouseProc = MouseHookProc;
        var module = Native.GetModuleHandleW(null);
        _mouseHook = Native.SetWindowsHookExW(Native.WH_MOUSE_LL, _mouseProc, module, 0);
        Log("INIT", $"mouseHook={(_mouseHook != IntPtr.Zero ? "OK" : "FAIL")}");

        // 2. WinEvent 钩子：窗口创建/显示/隐藏 + 前台切换
        _winEventProc = WinEventProc;
        _eventHook = Native.SetWinEventHook(
            Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _winEventProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
        var eventHook2 = Native.SetWinEventHook(
            Native.EVENT_OBJECT_CREATE, Native.EVENT_OBJECT_HIDE,
            IntPtr.Zero, _winEventProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
        Log("INIT", $"winEventHook fg={(_eventHook != IntPtr.Zero ? "OK" : "FAIL")} win={((eventHook2 != IntPtr.Zero ? "OK" : "FAIL"))}");

        // 3. UIA 焦点监听
        try
        {
            _focusHandler = OnUiaFocus;
            Automation.AddAutomationFocusChangedEventHandler(_focusHandler);
            Log("INIT", "uiaFocus=OK");
        }
        catch (Exception ex)
        {
            Log("INIT", $"uiaFocus=FAIL {ex.Message}");
        }

        // 4. 定时采样当前输入法/前台窗口
        var sampler = new Thread(() =>
        {
            while (_running)
            {
                Thread.Sleep(2000);
                if (!_running) break;
                try
                {
                    var fg = Native.GetForegroundWindow();
                    Native.GetWindowThreadProcessId(fg, out var pid);
                    var tid = Native.GetWindowThreadProcessId(fg, out _);
                    var hkl = Native.GetKeyboardLayout(tid).ToInt64() & 0xFFFF;
                    var lang = CultureInfo.GetCultureInfo((int)(hkl & 0x03FF))?.Name ?? "?";
                    Log("IME_SAMPLE", $"foreground=[{Cls(fg)} pid={pid}:{Proc(pid)}] hkl={hkl:X4} lang={lang}");
                }
                catch { }
            }
        }) { IsBackground = true };
        sampler.Start();

        // 5. 控制台 q 退出监听
        var reader = new Thread(() =>
        {
            while (_running)
            {
                try
                {
                    var line = Console.ReadLine();
                    if (line is not null && line.Trim().Equals("q", StringComparison.OrdinalIgnoreCase))
                    {
                        _running = false;
                        Native.PostThreadMessage(_mainThreadId, 0x0012, IntPtr.Zero, IntPtr.Zero); // WM_QUIT
                    }
                }
                catch { break; }
            }
        }) { IsBackground = true };
        reader.Start();

        // 6. 消息循环（低级钩子和 WinEvent 都依赖它）
        while (_running)
        {
            var ret = Native.GetMessage(out var msg, IntPtr.Zero, 0, 0);
            if (ret <= 0) break;
            Native.TranslateMessage(ref msg);
            Native.DispatchMessage(ref msg);
        }

        _running = false;
        if (_mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_mouseHook);
        if (_eventHook != IntPtr.Zero) Native.UnhookWinEvent(_eventHook);
        if (eventHook2 != IntPtr.Zero) Native.UnhookWinEvent(eventHook2);
        if (_focusHandler is not null)
        {
            try { Automation.RemoveAutomationFocusChangedEventHandler(_focusHandler); } catch { }
        }
        Log("END", "观测结束");
        Console.WriteLine("\n观测结束，日志已保存。请把 " + _logPath + " 发给我。");
        return 0;
    }
}
