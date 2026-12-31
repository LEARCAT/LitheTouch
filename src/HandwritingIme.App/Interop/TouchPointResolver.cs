using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace HandwritingIme.App.Interop;

/// <summary>
/// 把触摸事件与 WM_TOUCH 原始坐标统一解析成屏幕物理坐标。
/// 悬浮球与手写板的触摸拖动都经这里取点，避免各自再写一套漂移的窗口相对坐标逻辑。
/// </summary>
internal static class TouchPointResolver
{
    /// <summary>按下起点：取当前活动原始触点的 id 与屏幕坐标；拿不到原始数据时回落窗口坐标转换。</summary>
    public static int ResolveBegin(TouchRawTracker raw, TouchEventArgs e, UIElement relativeTo, out double x, out double y)
    {
        var rawId = raw.LatestId;
        if (!raw.TryGetPoint(rawId, out x, out y))
        {
            var point = relativeTo.PointToScreen(e.GetTouchPoint(relativeTo).Position);
            x = point.X;
            y = point.Y;
        }

        return rawId;
    }

    /// <summary>移动 / 收尾取点：优先指定触点的原始屏幕坐标，缺失时回落窗口坐标转换。</summary>
    public static bool TryResolve(
        TouchRawTracker raw,
        int rawId,
        TouchEventArgs e,
        UIElement relativeTo,
        out double x,
        out double y)
    {
        if (raw.TryGetPoint(rawId, out x, out y))
        {
            return true;
        }

        var point = relativeTo.PointToScreen(e.GetTouchPoint(relativeTo).Position);
        x = point.X;
        y = point.Y;
        return true;
    }
}
