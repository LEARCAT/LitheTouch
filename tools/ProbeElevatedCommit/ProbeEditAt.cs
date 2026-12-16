using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;

namespace ProbeElevatedCommit;

/// <summary>
/// 只查"点击点元素"和"焦点元素"的属性（不做 FindAll 子树遍历，避免 Chromium 卡死）。
/// 用于确定 WorkBuddy 输入框在该怎么识别。
/// </summary>
public static class ProbeEditAt
{
    private const string Log = @"C:\Users\learc\WorkBuddy\2026-12-14-00-24-23\probe-edit-at.log";

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void mouse_event(uint f, uint dx, uint dy, uint d, System.IntPtr e);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(System.IntPtr h);

    static void L(string s) => System.IO.File.AppendAllText(Log, $"[{System.DateTime.Now:HH:mm:ss.fff}] {s}\n");

    static string Dump(string label, AutomationElement? el)
    {
        if (el is null) return $"{label}: null";
        var sb = new System.Text.StringBuilder();
        sb.Append($"{label}: type={el.Current.ControlType?.ProgrammaticName} name='{el.Current.Name}' cls='{el.Current.ClassName}' pid={el.Current.ProcessId} rect=({el.Current.BoundingRectangle.X:F0},{el.Current.BoundingRectangle.Y:F0},{el.Current.BoundingRectangle.Width:F0},{el.Current.BoundingRectangle.Height:F0}) focusable={el.Current.IsKeyboardFocusable} enabled={el.Current.IsEnabled}");
        try { sb.Append($" valuePattern={el.TryGetCurrentPattern(ValuePattern.Pattern, out var vp)} readonly={(vp is ValuePattern v ? v.Current.IsReadOnly.ToString() : "n/a")}"); }
        catch (System.Exception ex) { sb.Append($" valuePattern=ERR:{ex.GetType().Name}"); }
        try { sb.Append($" textPattern={el.TryGetCurrentPattern(TextPattern.Pattern, out _)}"); }
        catch { sb.Append(" textPattern=ERR"); }
        return sb.ToString();
    }

    public static void Run()
    {
        System.IO.File.WriteAllText(Log, "");

        // 从日志读到的 WorkBuddy 窗口：pid=14084。置前它。
        var procs = Process.GetProcessById(14084);
        System.IntPtr h = procs.MainWindowHandle;
        L($"WorkBuddy hwnd={h} title='{procs.MainWindowTitle}'");
        if (h != System.IntPtr.Zero) { SetForegroundWindow(h); System.Threading.Thread.Sleep(400); }

        // 输入框坐标（从截图）：约 (280-490, 459-475)，点 (380,466)
        int[,] pts = { { 380, 466 }, { 350, 466 }, { 450, 466 }, { 320, 466 } };
        for (int i = 0; i < pts.GetLength(0); i++)
        {
            int x = pts[i, 0], y = pts[i, 1];
            SetCursorPos(x, y);
            System.Threading.Thread.Sleep(60);
            mouse_event(0x0002, 0, 0, 0, System.IntPtr.Zero);
            mouse_event(0x0004, 0, 0, 0, System.IntPtr.Zero);
            System.Threading.Thread.Sleep(500);

            var ptEl = AutomationElement.FromPoint(new System.Windows.Point(x, y));
            L($"=== 点 ({x},{y}) ===");
            L(Dump("FromPoint", ptEl));
            var focused = AutomationElement.FocusedElement;
            L(Dump("Focused  ", focused));

            // 父链：看 FromPoint 元素的父是不是 Edit/Document
            try
            {
                var cur = ptEl;
                for (int d = 1; d <= 4 && cur is not null; d++)
                {
                    var parent = TreeWalker.ControlViewWalker.GetParent(cur);
                    if (parent is null) break;
                    L("  parent[" + d + "]=" + Dump("  ", parent));
                    cur = parent;
                }
            }
            catch (System.Exception ex) { L("  parent walk ERR " + ex.GetType().Name); }
        }
        L("DONE");
    }
}
