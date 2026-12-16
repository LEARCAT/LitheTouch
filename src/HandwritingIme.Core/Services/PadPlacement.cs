using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>面板左上角坐标（与输入同单位，通常为 DIP）。</summary>
public readonly record struct PadLocation(double Left, double Top)
{
    public RectD ToRect(double width, double height) => new(Left, Top, width, height);
}

/// <summary>
/// 手写板定位：出现在鼠标附近，且必须完整落在当前显示器的工作区内（支持负坐标的多显示器）。
/// </summary>
public static class PadPlacement
{
    /// <summary>光标与面板边缘的间距。</summary>
    public const double DefaultOffset = 18;

    public static PadLocation Compute(
        double cursorX,
        double cursorY,
        RectD workingArea,
        double padWidth,
        double padHeight,
        double offset = DefaultOffset)
    {
        padWidth = Math.Max(0, padWidth);
        padHeight = Math.Max(0, padHeight);
        offset = Math.Max(0, offset);

        // 水平方向：优先放在光标右侧，放不下则翻到左侧。
        var left = cursorX + offset;
        if (left + padWidth > workingArea.Right)
        {
            left = cursorX - padWidth - offset;
        }

        // 垂直方向：优先放在光标下方，放不下则翻到上方（避免挡住光标附近内容）。
        var top = cursorY + offset;
        if (top + padHeight > workingArea.Bottom)
        {
            top = cursorY - padHeight - offset;
        }

        // 最后夹回工作区，处理"面板比工作区还大"或光标贴边的情况。
        left = ClampToArea(left, workingArea.Left, workingArea.Right, padWidth);
        top = ClampToArea(top, workingArea.Top, workingArea.Bottom, padHeight);

        return new PadLocation(left, top);
    }

    private static double ClampToArea(double value, double areaStart, double areaEnd, double size)
    {
        var max = areaEnd - size;
        if (max < areaStart)
        {
            // 面板比工作区更大：贴住工作区起始边，保证左上角可见。
            return areaStart;
        }

        return NmCompat.Clamp(value, areaStart, max);
    }
}
