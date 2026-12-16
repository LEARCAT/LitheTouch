using HandwritingIme.Core.Models;

namespace HandwritingIme.Tests;

/// <summary>测试辅助：快速构造笔迹。</summary>
internal static class TestData
{
    public static InkStroke Stroke(int id, params (double X, double Y)[] points)
    {
        var inkPoints = points.Select(p => new InkPoint((float)p.X, (float)p.Y)).ToArray();
        return new InkStroke(id, inkPoints);
    }

    /// <summary>模拟一个横向笔画：从 (left, y) 到 (left + width, y)。</summary>
    public static InkStroke HorizontalStroke(int id, double left, double y, double width)
        => Stroke(id, (left, y), (left + width / 2, y), (left + width, y));
}
