using System.Runtime.InteropServices;
using System.Diagnostics;

namespace ProbeElevatedCommit;

/// <summary>实测：点击 WorkBuddy 输入框 → 手写板面板出现的耗时（多次取平均）。</summary>
public static class SpeedTest
{
    private const string Log = @"C:\Users\learc\WorkBuddy\2026-12-14-00-24-23\speed-test.log";

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(System.IntPtr h);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint f, uint dx, uint dy, uint d, System.IntPtr e);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, System.IntPtr p);
    delegate bool EnumProc(System.IntPtr h, System.IntPtr p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(System.IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(System.IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(System.IntPtr h);

    static void L(string s) => System.IO.File.AppendAllText(Log, $"[{System.DateTime.Now:HH:mm:ss.fff}] {s}\n");

    public static void Run()
    {
        System.IO.File.WriteAllText(Log, "");
        var wb = Process.GetProcessById(14084);
        SetForegroundWindow(wb.MainWindowHandle);
        System.Threading.Thread.Sleep(400);

        var pts = new System.Collections.Generic.List<(int x, int y)> { (380, 466), (450, 466) };
        for (int r = 0; r < 3; r++)
        {
            foreach (var (x, y) in pts)
            {
                // 确保面板关着
                if (LitheWindowsCount() > 0)
                {
                    // 用托盘热键关：这里直接点自己任务栏图标不可靠，交给 App 的点击收起——点桌面
                    SetCursorPos(1600, 400);
                    System.Threading.Thread.Sleep(50);
                    mouse_event(0x0002, 0, 0, 0, System.IntPtr.Zero);
                    mouse_event(0x0004, 0, 0, 0, System.IntPtr.Zero);
                    System.Threading.Thread.Sleep(400);
                }
                SetForegroundWindow(wb.MainWindowHandle);
                System.Threading.Thread.Sleep(150);
                var before = LitheWindowsCount();
                var sw = Stopwatch.StartNew();
                SetCursorPos(x, y);
                System.Threading.Thread.Sleep(40);
                mouse_event(0x0002, 0, 0, 0, System.IntPtr.Zero);
                mouse_event(0x0004, 0, 0, 0, System.IntPtr.Zero);
                for (int i = 0; i < 120; i++)
                {
                    System.Threading.Thread.Sleep(20);
                    if (LitheWindowsCount() > before)
                    {
                        L($"点({x},{y}) 第{r + 1}轮：面板出现耗时 {sw.ElapsedMilliseconds}ms");
                        goto next;
                    }
                }
                L($"点({x},{y}) 第{r + 1}轮：2.4s 内未弹出（超时）");
            next:;
            }
        }
        L("DONE");
    }

    static int LitheWindowsCount()
    {
        int n = 0;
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
            {
                n++;
            }
            return true;
        }, System.IntPtr.Zero);
        return n;
    }
}
