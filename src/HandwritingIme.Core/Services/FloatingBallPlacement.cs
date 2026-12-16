using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>悬浮球吸附到的屏幕边缘。</summary>
public enum BallDockEdge
{
    None = 0,
    Left = 1,
    Right = 2,
    Top = 3,
    Bottom = 4,
}

/// <summary>悬浮球左上角坐标（DIP）与吸边状态。</summary>
public readonly record struct FloatingBallPosition(double Left, double Top, BallDockEdge Edge);

/// <summary>
/// 悬浮球定位：拖动结束后靠边吸附、越界夹回工作区、恢复上次位置。
/// 坐标单位为逻辑像素（DIP），调用方负责按显示器缩放比换算，因此多显示器（含负坐标）与高 DPI 都能覆盖。
/// </summary>
public static class FloatingBallPlacement
{
    /// <summary>距离边缘小于该值时吸附。</summary>
    public const double DefaultSnapThreshold = 24;

    /// <summary>吸附后与边缘保留的间距。</summary>
    public const double DefaultMargin = 6;

    /// <summary>拖动结束：先夹回工作区，再吸附到最近的边缘。</summary>
    public static FloatingBallPosition Resolve(
        double left,
        double top,
        double size,
        RectD workArea,
        double snapThreshold = DefaultSnapThreshold,
        double margin = DefaultMargin)
    {
        size = Math.Max(1, size);
        snapThreshold = Math.Max(0, snapThreshold);
        margin = Math.Max(0, margin);

        var clampedLeft = Clamp(left, workArea.Left + margin, workArea.Right - size - margin);
        var clampedTop = Clamp(top, workArea.Top + margin, workArea.Bottom - size - margin);

        var toLeft = clampedLeft - (workArea.Left + margin);
        var toRight = (workArea.Right - size - margin) - clampedLeft;
        var toTop = clampedTop - (workArea.Top + margin);
        var toBottom = (workArea.Bottom - size - margin) - clampedTop;

        var nearest = Math.Min(Math.Min(toLeft, toRight), Math.Min(toTop, toBottom));
        if (nearest > snapThreshold)
        {
            return new FloatingBallPosition(clampedLeft, clampedTop, BallDockEdge.None);
        }

        if (nearest == toLeft)
        {
            return new FloatingBallPosition(workArea.Left + margin, clampedTop, BallDockEdge.Left);
        }

        if (nearest == toRight)
        {
            return new FloatingBallPosition(workArea.Right - size - margin, clampedTop, BallDockEdge.Right);
        }

        if (nearest == toTop)
        {
            return new FloatingBallPosition(clampedLeft, workArea.Top + margin, BallDockEdge.Top);
        }

        return new FloatingBallPosition(clampedLeft, workArea.Bottom - size - margin, BallDockEdge.Bottom);
    }

    /// <summary>
    /// 恢复持久化位置：没有记录或记录落在工作区之外（显示器被拔掉 / 分辨率变化）时，
    /// 回到右侧垂直居中的默认位置。
    /// </summary>
    public static FloatingBallPosition Restore(
        double? left,
        double? top,
        double size,
        RectD workArea,
        double margin = DefaultMargin)
    {
        if (left is null || top is null)
        {
            return DefaultPosition(size, workArea, margin);
        }

        var clampedLeft = Clamp(left.Value, workArea.Left, workArea.Right - size);
        var clampedTop = Clamp(top.Value, workArea.Top, workArea.Bottom - size);

        // 完全在工作区外（例如原来的副屏没了）时回到默认位置。
        var visible = left.Value >= workArea.Left - size
            && left.Value <= workArea.Right
            && top.Value >= workArea.Top - size
            && top.Value <= workArea.Bottom;

        return visible
            ? new FloatingBallPosition(clampedLeft, clampedTop, BallDockEdge.None)
            : DefaultPosition(size, workArea, margin);
    }

    /// <summary>默认位置：工作区右侧、垂直居中。</summary>
    public static FloatingBallPosition DefaultPosition(double size, RectD workArea, double margin = DefaultMargin)
    {
        size = Math.Max(1, size);
        var left = workArea.Right - size - margin;
        var top = workArea.Top + ((workArea.Height - size) / 2);
        return new FloatingBallPosition(left, top, BallDockEdge.Right);
    }

    private static double Clamp(double value, double min, double max)
    {
        if (max < min)
        {
            return min;
        }

        return NmCompat.Clamp(value, min, max);
    }
}
