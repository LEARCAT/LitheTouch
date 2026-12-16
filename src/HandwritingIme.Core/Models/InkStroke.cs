namespace HandwritingIme.Core.Models;

/// <summary>
/// 一笔（按下到抬起之间的连续采样点）。构造后不可变，便于撤销/重做与线程间传递。
/// </summary>
public sealed class InkStroke
{
    private readonly InkPoint[] _points;

    public InkStroke(int id, IEnumerable<InkPoint> points)
    {
        NmCompat.ThrowIfNull(points);

        Id = id;
        _points = points.Where(p => p.IsValid).ToArray();
        Bounds = RectD.FromPoints(_points);
        Length = ComputeLength(_points);
    }

    public int Id { get; }

    public IReadOnlyList<InkPoint> Points => _points;

    public RectD Bounds { get; }

    public double Length { get; }

    public int PointCount => _points.Length;

    public bool IsEmpty => _points.Length == 0;

    public InkPoint First => _points.Length > 0 ? _points[0] : default;

    public InkPoint Last => _points.Length > 0 ? _points[^1] : default;

    private static double ComputeLength(InkPoint[] points)
    {
        var length = 0d;
        for (var i = 1; i < points.Length; i++)
        {
            length += points[i].DistanceTo(points[i - 1]);
        }

        return length;
    }

    public override string ToString()
        => $"InkStroke#{Id} points={PointCount} bounds={Bounds}";
}
