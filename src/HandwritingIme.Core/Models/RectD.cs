namespace HandwritingIme.Core.Models;

/// <summary>
/// 与平台无关的矩形（左上角 + 宽高），用于笔迹包围盒、书写区分割和面板定位。
/// 刻意不使用 System.Drawing / System.Windows 类型，保证 Core 可在任意平台运行与测试。
/// </summary>
public readonly record struct RectD(double X, double Y, double Width, double Height)
{
    public static RectD Empty => new(0, 0, 0, 0);

    public double Left => X;

    public double Top => Y;

    public double Right => X + Width;

    public double Bottom => Y + Height;

    public double CenterX => X + (Width / 2);

    public double CenterY => Y + (Height / 2);

    /// <summary>宽高都为 0（例如单点笔迹）时视为空。</summary>
    public bool IsEmpty => Width <= 0 && Height <= 0;

    public static RectD FromPoints(IEnumerable<InkPoint> points)
    {
        NmCompat.ThrowIfNull(points);

        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        var any = false;

        foreach (var p in points)
        {
            if (!p.IsValid)
            {
                continue;
            }

            any = true;
            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
        }

        return any ? new RectD(minX, minY, maxX - minX, maxY - minY) : Empty;
    }

    public static RectD FromBounds(double left, double top, double right, double bottom)
        => new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));

    public RectD Union(RectD other)
        => FromBounds(
            Math.Min(Left, other.Left),
            Math.Min(Top, other.Top),
            Math.Max(Right, other.Right),
            Math.Max(Bottom, other.Bottom));

    public RectD Inflate(double dx, double dy)
        => new(X - dx, Y - dy, Math.Max(0, Width + (2 * dx)), Math.Max(0, Height + (2 * dy)));

    public bool Contains(double x, double y) => x >= Left && x <= Right && y >= Top && y <= Bottom;

    public bool IntersectsWith(RectD other)
        => Left <= other.Right && other.Left <= Right && Top <= other.Bottom && other.Top <= Bottom;

    /// <summary>两个矩形在水平方向上的间隙（重叠时为 0）。</summary>
    public double HorizontalGapTo(RectD other)
        => Math.Max(0, Math.Max(other.Left - Right, Left - other.Right));

    public override string ToString()
        => $"RectD({X:0.##},{Y:0.##},{Width:0.##}x{Height:0.##})";
}
