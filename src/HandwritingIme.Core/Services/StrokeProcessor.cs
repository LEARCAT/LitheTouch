using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>横向聚合后的一组笔迹（一个字块）。</summary>
public sealed record StrokeGroup(int Index, IReadOnlyList<InkStroke> Strokes, RectD Bounds)
{
    public bool IsEmpty => Strokes.Count == 0;
}

/// <summary>
/// 笔迹处理：去重、抽稀（RDP）、等距重采样、包围盒、按横向间距切字。
/// 全部为纯函数，不依赖任何 UI / Win32 类型，可在 Linux 上直接单元测试。
/// </summary>
public static class StrokeProcessor
{
    public const double DefaultSimplifyTolerance = 0.75;
    public const int DefaultResampleCount = 48;

    /// <summary>采样时的最小点间距（DIP）：低于该距离的点对识别没有贡献，只会拖慢识别。</summary>
    public const double MinimumSampleDistance = 1.5;

    /// <summary>是否应把 <paramref name="next"/> 追加进当前笔迹（距上一采样点足够远）。</summary>
    public static bool ShouldAppendSample(
        IReadOnlyList<InkPoint> points,
        InkPoint next,
        double minDistance = MinimumSampleDistance)
    {
        NmCompat.ThrowIfNull(points);

        if (!next.IsValid)
        {
            return false;
        }

        return points.Count == 0 || points[^1].DistanceTo(next) >= Math.Max(0, minDistance);
    }

    /// <summary>去掉相邻的过近点（抖动/鼠标重复事件），保留首尾点。</summary>
    public static IReadOnlyList<InkPoint> RemoveConsecutiveDuplicates(IReadOnlyList<InkPoint> points, double minDistance = 0.5)
    {
        NmCompat.ThrowIfNull(points);

        var result = new List<InkPoint>(points.Count);
        foreach (var point in points)
        {
            if (!point.IsValid)
            {
                continue;
            }

            if (result.Count == 0)
            {
                result.Add(point);
                continue;
            }

            if (point.DistanceTo(result[^1]) >= minDistance)
            {
                result.Add(point);
            }
            else
            {
                // 过近时用最新点覆盖，既避免点爆炸，又能保留最后的压感/时间信息。
                result[^1] = point;
            }
        }

        return result;
    }

    /// <summary>
    /// Ramer–Douglas–Peucker 抽稀。压感随点的保留一起保留。
    /// tolerance &lt;= 0 时仅做去重。
    /// </summary>
    public static IReadOnlyList<InkPoint> Simplify(IReadOnlyList<InkPoint> points, double tolerance = DefaultSimplifyTolerance)
    {
        NmCompat.ThrowIfNull(points);

        var deduped = RemoveConsecutiveDuplicates(points);
        if (tolerance <= 0 || deduped.Count <= 2)
        {
            return deduped;
        }

        var keep = new bool[deduped.Count];
        keep[0] = true;
        keep[^1] = true;

        var stack = new Stack<(int First, int Last)>();
        stack.Push((0, deduped.Count - 1));

        while (stack.Count > 0)
        {
            var (first, last) = stack.Pop();
            if (last - first < 2)
            {
                continue;
            }

            var maxDistance = 0d;
            var maxIndex = -1;

            for (var i = first + 1; i < last; i++)
            {
                var distance = PerpendicularDistance(deduped[i], deduped[first], deduped[last]);
                if (distance > maxDistance)
                {
                    maxDistance = distance;
                    maxIndex = i;
                }
            }

            if (maxIndex >= 0 && maxDistance > tolerance)
            {
                keep[maxIndex] = true;
                stack.Push((first, maxIndex));
                stack.Push((maxIndex, last));
            }
        }

        var result = new List<InkPoint>();
        for (var i = 0; i < deduped.Count; i++)
        {
            if (keep[i])
            {
                result.Add(deduped[i]);
            }
        }

        return result;
    }

    /// <summary>按弧长等距重采样，供固定输入尺寸的模型（如未来的 ONNX 单字模型）使用。</summary>
    public static IReadOnlyList<InkPoint> Resample(IReadOnlyList<InkPoint> points, int count = DefaultResampleCount)
    {
        NmCompat.ThrowIfNull(points);

        var deduped = RemoveConsecutiveDuplicates(points);
        if (count < 2 || deduped.Count < 2)
        {
            return deduped;
        }

        var cumulative = new double[deduped.Count];
        for (var i = 1; i < deduped.Count; i++)
        {
            cumulative[i] = cumulative[i - 1] + deduped[i].DistanceTo(deduped[i - 1]);
        }

        var total = cumulative[^1];
        if (total <= double.Epsilon)
        {
            return new[] { deduped[0] };
        }

        var step = total / (count - 1);
        var result = new List<InkPoint>(count) { deduped[0] };
        var segment = 1;

        for (var i = 1; i < count - 1; i++)
        {
            var target = step * i;
            while (segment < deduped.Count - 1 && cumulative[segment] < target)
            {
                segment++;
            }

            var segmentStart = cumulative[segment - 1];
            var segmentLength = cumulative[segment] - segmentStart;
            var t = segmentLength <= double.Epsilon ? 0d : (target - segmentStart) / segmentLength;

            result.Add(Interpolate(deduped[segment - 1], deduped[segment], t));
        }

        result.Add(deduped[^1]);
        return result;
    }

    /// <summary>所有笔迹的整体包围盒。</summary>
    public static RectD GetBounds(IEnumerable<InkStroke> strokes)
    {
        NmCompat.ThrowIfNull(strokes);

        double left = double.MaxValue, top = double.MaxValue;
        double right = double.MinValue, bottom = double.MinValue;
        var any = false;

        foreach (var stroke in strokes)
        {
            if (stroke.IsEmpty)
            {
                continue;
            }

            any = true;
            left = Math.Min(left, stroke.Bounds.Left);
            top = Math.Min(top, stroke.Bounds.Top);
            right = Math.Max(right, stroke.Bounds.Right);
            bottom = Math.Max(bottom, stroke.Bounds.Bottom);
        }

        return any ? RectD.FromBounds(left, top, right, bottom) : RectD.Empty;
    }

    /// <summary>
    /// 送入识别前的标准化：抽稀 + 去重。保持笔迹顺序与 Id。
    /// </summary>
    public static IReadOnlyList<InkStroke> PrepareForRecognition(IEnumerable<InkStroke> strokes, double tolerance = DefaultSimplifyTolerance)
    {
        NmCompat.ThrowIfNull(strokes);

        return strokes
            .Where(s => !s.IsEmpty)
            .Select(s => new InkStroke(s.Id, Simplify(s.Points, tolerance)))
            .Where(s => !s.IsEmpty)
            .ToArray();
    }

    /// <summary>
    /// 连续书写模式下按横向间隙切分字块。
    /// gapThreshold = max(minGap, 参考高度 * gapRatio)，参考高度取各笔迹高度的平均值。
    /// </summary>
    public static IReadOnlyList<StrokeGroup> SegmentIntoCharacters(
        IEnumerable<InkStroke> strokes,
        double gapRatio = 0.45,
        double minGap = 10)
    {
        NmCompat.ThrowIfNull(strokes);

        var ordered = strokes
            .Where(s => !s.IsEmpty)
            .OrderBy(s => s.Bounds.Left)
            .ThenBy(s => s.Bounds.Top)
            .ToList();

        if (ordered.Count == 0)
        {
            return Array.Empty<StrokeGroup>();
        }

        var heights = ordered.Select(s => s.Bounds.Height).Where(h => h > 0).ToArray();
        var referenceHeight = heights.Length > 0 ? heights.Average() : ordered.Average(s => s.Bounds.Width);
        var gapThreshold = Math.Max(minGap, referenceHeight * Math.Max(0, gapRatio));

        var groups = new List<StrokeGroup>();
        var current = new List<InkStroke> { ordered[0] };
        var currentBounds = ordered[0].Bounds;

        for (var i = 1; i < ordered.Count; i++)
        {
            var stroke = ordered[i];
            var gap = currentBounds.HorizontalGapTo(stroke.Bounds);

            if (gap > gapThreshold)
            {
                groups.Add(new StrokeGroup(groups.Count, current.ToArray(), currentBounds));
                current = new List<InkStroke> { stroke };
                currentBounds = stroke.Bounds;
            }
            else
            {
                current.Add(stroke);
                currentBounds = currentBounds.Union(stroke.Bounds);
            }
        }

        groups.Add(new StrokeGroup(groups.Count, current.ToArray(), currentBounds));
        return groups;
    }

    private static InkPoint Interpolate(InkPoint a, InkPoint b, double t)
    {
        var x = (float)(a.X + ((b.X - a.X) * t));
        var y = (float)(a.Y + ((b.Y - a.Y) * t));
        var pressure = (float)(a.Pressure + ((b.Pressure - a.Pressure) * t));
        var timestamp = (long)(a.Timestamp + ((b.Timestamp - a.Timestamp) * t));
        return new InkPoint(x, y, pressure, timestamp);
    }

    private static double PerpendicularDistance(InkPoint point, InkPoint lineStart, InkPoint lineEnd)
    {
        double x0 = point.X, y0 = point.Y;
        double x1 = lineStart.X, y1 = lineStart.Y;
        double x2 = lineEnd.X, y2 = lineEnd.Y;

        var dx = x2 - x1;
        var dy = y2 - y1;
        var denominator = Math.Sqrt((dx * dx) + (dy * dy));

        if (denominator <= double.Epsilon)
        {
            return Math.Sqrt(((x0 - x1) * (x0 - x1)) + ((y0 - y1) * (y0 - y1)));
        }

        return Math.Abs((dy * x0) - (dx * y0) + (x2 * y1) - (y2 * x1)) / denominator;
    }
}
