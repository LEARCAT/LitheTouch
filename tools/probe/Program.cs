using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

class Program
{
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X; public int Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    static bool Contains(System.Windows.Rect r, int x, int y) =>
        x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom;

    [STAThread]
    static void Main(string[] args)
    {
        GetCursorPos(out var cp);
        Console.WriteLine($"光标=({cp.X},{cp.Y})");
        var hwnd = WindowFromPoint(new POINT { X = cp.X, Y = cp.Y });
        GetWindowThreadProcessId(hwnd, out var pid);
        Console.WriteLine($"窗口pid={pid}");

        // 1. FromPoint 基准
        var sw = Stopwatch.StartNew();
        var fp = AutomationElement.FromPoint(new System.Windows.Point(cp.X, cp.Y));
        sw.Stop();
        Console.WriteLine($"FromPoint: {sw.Elapsed.TotalMilliseconds:F0}ms => {fp?.Current.ControlType?.ProgrammaticName} rect={fp?.Current.BoundingRectangle}");

        // 2. FocusedElement
        sw.Restart();
        var fe = AutomationElement.FocusedElement;
        sw.Stop();
        Console.WriteLine($"FocusedElement: {sw.Elapsed.TotalMilliseconds:F0}ms => {fe?.Current.ControlType?.ProgrammaticName} rect={fe?.Current.BoundingRectangle}");

        // 3. 从 FocusedElement 用 RawViewWalker 深度搜索包含点击点的 Custom 元素（限时）
        if (fe != null)
        {
            sw.Restart();
            int visited = 0, found = 0;
            var deadline = sw.ElapsedMilliseconds + 2000;
            var q = new System.Collections.Generic.Queue<(AutomationElement e, int d)>();
            q.Enqueue((fe, 0));
            var walker = TreeWalker.RawViewWalker;
            while (q.Count > 0 && sw.ElapsedMilliseconds < deadline && visited < 400)
            {
                var (e, d) = q.Dequeue(); visited++;
                try
                {
                    var info = e.Current;
                    if (info.ProcessId == pid && Contains(info.BoundingRectangle, cp.X, cp.Y)
                        && info.BoundingRectangle.Width > 40 && info.BoundingRectangle.Height >= 12
                        && info.BoundingRectangle.Height <= 250)
                    {
                        found++;
                        if (found <= 6)
                            Console.WriteLine($"  命中#{found}: {info.ControlType?.ProgrammaticName} rect={info.BoundingRectangle} depth={d} t={sw.Elapsed.TotalMilliseconds:F0}ms");
                    }
                    if (d < 10)
                    {
                        var c = walker.GetFirstChild(e);
                        while (c != null && sw.ElapsedMilliseconds < deadline)
                        { q.Enqueue((c, d + 1)); c = walker.GetNextSibling(c); }
                    }
                }
                catch { }
            }
            sw.Stop();
            Console.WriteLine($"FocusedElement子树搜索: 耗时{sw.Elapsed.TotalMilliseconds:F0}ms 遍历{visited}节点 命中{found}");
        }

        // 4. 再测一次 FromPoint（看是否有缓存效应）
        sw.Restart();
        fp = AutomationElement.FromPoint(new System.Windows.Point(cp.X, cp.Y));
        sw.Stop();
        Console.WriteLine($"FromPoint第二次: {sw.Elapsed.TotalMilliseconds:F0}ms");
    }
}
