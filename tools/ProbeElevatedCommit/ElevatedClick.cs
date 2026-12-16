using System.Runtime.InteropServices;
using System.Diagnostics;

namespace ProbeElevatedCommit;

/// <summary>管理员权限下的点击测试：置前 WorkBuddy，点输入框，测量弹板窗口出现耗时。</summary>
public static class ElevatedClick
{
    private const string Log = @"C:\Users\learc\WorkBuddy\2026-12-14-00-24-23\elevated-click.log";

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint f, uint dx, uint dy, uint d, IntPtr e);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr p);
    delegate bool EnumProc(IntPtr h, IntPtr p);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }

    static void L(string s) => System.IO.File.AppendAllText(Log, $"[{DateTime.Now:HH:mm:ss.fff}] {s}\n");

    public static void Run()
    {
        System.IO.File.WriteAllText(Log, "");
        IntPtr wb = new(66780);
        ShowWindow(wb, 9); SetForegroundWindow(wb);
        System.Threading.Thread.Sleep(500);
        L($"foreground={GetForegroundWindow()} (wb={wb})");

        // 收集点击前 LitheTouch 的可见窗口
        var before = LitheWindows();
        L("before windows: " + string.Join(", ", before));

        var sw = Stopwatch.StartNew();
        SetCursorPos(420, 398);
        System.Threading.Thread.Sleep(50);
        mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
        mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
        L("clicked (420,398)");

        for (var i = 0; i < 160; i++)
        {
            System.Threading.Thread.Sleep(25);
            var now = LitheWindows();
            var added = now.Where(h => !before.Contains(h)).ToList();
            if (added.Count > 0)
            {
                L($"PANEL APPEARED after {sw.ElapsedMilliseconds}ms, new windows={string.Join(",", added)}");
                foreach (var h in added)
                {
                    GetWindowRect(h, out var r);
                    L($"  new window {h}: rect=({r.L},{r.T},{r.R},{r.B}) size={r.R-r.L}x{r.B-r.T}");
                }
                break;
            }
        }
        L("done");
    }

    private static List<IntPtr> LitheWindows()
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
            {
                list.Add(h);
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
