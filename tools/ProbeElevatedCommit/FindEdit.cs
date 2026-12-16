using System.Windows.Automation;

namespace ProbeElevatedCommit;

/// <summary>枚举 WorkBuddy(pid 14084) UIA 树里的 Edit 元素及其屏幕坐标。</summary>
public static class FindEdit
{
    private const string Log = @"C:\Users\learc\WorkBuddy\2026-12-14-00-24-23\find-edit.log";
    static void L(string s) => System.IO.File.AppendAllText(Log, s + "\n");

    public static void Run()
    {
        System.IO.File.WriteAllText(Log, "");
        var desktop = AutomationElement.RootElement;
        var cond = new PropertyCondition(AutomationElement.ProcessIdProperty, 14084);
        var wins = desktop.FindAll(TreeScope.Children, cond);
        L($"WorkBuddy windows: {wins.Count}");
        foreach (AutomationElement win in wins)
        {
            L($"WIN {win.Current.Name} rect={win.Current.BoundingRectangle}");
            var all = win.FindAll(TreeScope.Descendants, Condition.TrueCondition);
            L($"  descendants: {all.Count}");
            foreach (AutomationElement el in all)
            {
                var ct = el.Current.ControlType?.ProgrammaticName ?? "?";
                if (ct.Contains("Edit") || ct.Contains("Document"))
                {
                    var r = el.Current.BoundingRectangle;
                    L($"  {ct} name='{Trunc(el.Current.Name)}' rect=({r.X},{r.Y},{r.Width},{r.Height})");
                }
            }
        }
        L("done");
    }

    static string Trunc(string? s) => s is null ? "" : (s.Length > 40 ? s[..40] : s);
}
