using System.Runtime.InteropServices;
using System.Diagnostics;

namespace ProbeElevatedCommit;

/// <summary>
/// 端到端测试"位置记忆"：点美团备注框 → 手动弹板(Ctrl+Alt+H)记忆 → 关板 → 再点备注框 → 应自动弹。
/// 全程以管理员权限运行（与 LitheTouch / 美团同权限），截图 + 日志留证。
/// </summary>
public static class MemorySpotTest
{
    private const string Log = @"C:\Users\learc\WorkBuddy\2026-12-14-00-24-23\memory-spot-test.log";
    private const string SettingsPath = @"C:\Users\learc\AppData\Roaming\LitheTouch\settings.json";

    private const int MeituanHwnd = 2228762;
    private const int RemarkX = 200;
    private const int RemarkY = 992;

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint f, uint dx, uint dy, uint d, IntPtr e);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr p);
    delegate bool EnumProc(IntPtr h, IntPtr p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);

    static void L(string s) => System.IO.File.AppendAllText(Log, $"[{DateTime.Now:HH:mm:ss.fff}] {s}\n");

    public static void Run()
    {
        System.IO.File.WriteAllText(Log, "");
        L("=== 位置记忆端到端测试开始 ===");

        var before = LitheWindows();
        L("初始手写板窗口数=" + before.Count);
        L("settings 记忆点(测试前)=" + CountSpotsInSettings());

        // 0. 先确保手写板是关的：如果开着，点托盘/热键关掉。
        if (before.Count > 0)
        {
            HotkeyCtrlAltH();
            System.Threading.Thread.Sleep(600);
            L("预关闭手写板后窗口数=" + LitheWindows().Count);
        }

        // 1. 置前美团，点备注框（此时不会自动弹——AWT 无信号）
        IntPtr mt = new(MeituanHwnd);
        ShowWindow(mt, 9);
        SetForegroundWindow(mt);
        System.Threading.Thread.Sleep(500);
        L("前台=" + GetForegroundWindow() + " (美团=" + MeituanHwnd + ")");

        SetCursorPos(RemarkX, RemarkY);
        System.Threading.Thread.Sleep(80);
        Click();
        L($"① 点击备注框 ({RemarkX},{RemarkY})，等待 2.2s 观察是否自动弹");
        System.Threading.Thread.Sleep(2200);
        L("① 之后手写板窗口数=" + LitheWindows().Count + "（应为 0，因为还没记忆）");

        // 2. 手动打开手写板（Ctrl+Alt+H）→ 应记住刚才点击的位置
        HotkeyCtrlAltH();
        System.Threading.Thread.Sleep(1000);
        L("② 手动弹板(Ctrl+Alt+H)后窗口数=" + LitheWindows().Count + "（应 >0）");
        L("② settings 记忆点数=" + CountSpotsInSettings() + "（应为 1）");

        // 3. 关掉手写板（再按一次热键）
        HotkeyCtrlAltH();
        System.Threading.Thread.Sleep(700);
        L("③ 关闭手写板后窗口数=" + LitheWindows().Count + "（应为 0）");

        // 4. 再点备注框 → 应该自动弹（记忆命中）
        SetForegroundWindow(mt);
        System.Threading.Thread.Sleep(300);
        SetCursorPos(RemarkX, RemarkY);
        System.Threading.Thread.Sleep(80);
        Click();
        L($"④ 再次点击备注框 ({RemarkX},{RemarkY})，等待 2.2s");
        System.Threading.Thread.Sleep(2200);
        var after = LitheWindows();
        L("④ 之后手写板窗口数=" + after.Count + "（应 >0 = 记忆命中自动弹板成功）");

        // 5. 对照：点美团非输入区（标题栏空白处左上 700,10）→ 不应弹
        HotkeyCtrlAltH(); // 先确保关
        System.Threading.Thread.Sleep(600);
        if (LitheWindows().Count > 0) { HotkeyCtrlAltH(); System.Threading.Thread.Sleep(600); }
        SetForegroundWindow(mt);
        System.Threading.Thread.Sleep(300);
        SetCursorPos(900, 8);
        System.Threading.Thread.Sleep(80);
        Click();
        System.Threading.Thread.Sleep(1500);
        L("⑤ 对照：点非输入区(900,8)后窗口数=" + LitheWindows().Count + "（应为 0，不误弹）");

        L("=== 测试结束 ===");
    }

    static void Click()
    {
        mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
        System.Threading.Thread.Sleep(30);
        mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
    }

    static void HotkeyCtrlAltH()
    {
        // Ctrl=0x11, Alt=0x12, H=0x48
        keybd_event(0x11, 0, 0, IntPtr.Zero);
        keybd_event(0x12, 0, 0, IntPtr.Zero);
        keybd_event(0x48, 0, 0, IntPtr.Zero);
        System.Threading.Thread.Sleep(60);
        keybd_event(0x48, 0, 2, IntPtr.Zero);
        keybd_event(0x12, 0, 2, IntPtr.Zero);
        keybd_event(0x11, 0, 2, IntPtr.Zero);
    }

    static int CountSpotsInSettings()
    {
        try
        {
            var json = System.IO.File.ReadAllText(SettingsPath);
            // 简单计数 "RememberedInputSpots":[ ... 里的 { 数量
            var idx = json.IndexOf("RememberedInputSpots", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return -1;
            var tail = json.Substring(idx);
            var lb = tail.IndexOf('[');
            var rb = tail.IndexOf(']');
            if (lb < 0 || rb < 0 || rb <= lb) return 0;
            var arr = tail.Substring(lb, rb - lb + 1);
            return arr.Split('{').Length - 1;
        }
        catch (Exception ex)
        {
            L("读取 settings 失败: " + ex.Message);
            return -2;
        }
    }

    static List<IntPtr> LitheWindows()
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            var sb = new System.Text.StringBuilder(256);
            GetClassName(h, sb, 256);
            var cls = sb.ToString();
            var tb = new System.Text.StringBuilder(256);
            GetWindowText(h, tb, 256);
            var title = tb.ToString();
            if (cls.Contains("HandwritingIme") && title != "轻格手写悬浮球")
                list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
