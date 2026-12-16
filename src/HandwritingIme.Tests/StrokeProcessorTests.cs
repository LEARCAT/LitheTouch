using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class StrokeProcessorTests
{
    [Fact]
    public void RemoveConsecutiveDuplicates_DropsNearPoints()
    {
        var points = new[]
        {
            new InkPoint(0, 0),
            new InkPoint(0.1f, 0),
            new InkPoint(10, 0),
            new InkPoint(20, 0),
        };

        var result = StrokeProcessor.RemoveConsecutiveDuplicates(points);

        Assert.Equal(3, result.Count);
        Assert.Equal(0.1f, result[0].X, 3); // 过近点用最新点覆盖
        Assert.Equal(20, result[^1].X, 3);
    }

    [Fact]
    public void RemoveConsecutiveDuplicates_SkipsInvalidPoints()
    {
        var points = new[]
        {
            new InkPoint(0, 0),
            new InkPoint(float.NaN, 5),
            new InkPoint(5, 5),
        };

        var result = StrokeProcessor.RemoveConsecutiveDuplicates(points);

        Assert.Equal(2, result.Count);
        Assert.All(result, p => Assert.True(p.IsValid));
    }

    [Fact]
    public void Simplify_RemovesCollinearPoints()
    {
        var points = new[]
        {
            new InkPoint(0, 0),
            new InkPoint(5, 0),
            new InkPoint(10, 0),
            new InkPoint(15, 0),
            new InkPoint(20, 0),
        };

        var result = StrokeProcessor.Simplify(points, 0.5);

        Assert.Equal(2, result.Count);
        Assert.Equal(0, result[0].X, 3);
        Assert.Equal(20, result[^1].X, 3);
    }

    [Fact]
    public void Simplify_KeepsCornerPoints()
    {
        var points = new[]
        {
            new InkPoint(0, 0),
            new InkPoint(10, 0),
            new InkPoint(10, 20),
            new InkPoint(20, 20),
        };

        var result = StrokeProcessor.Simplify(points, 0.5);

        Assert.Equal(4, result.Count);
    }

    [Fact]
    public void Simplify_NonPositiveTolerance_OnlyDeduplicates()
    {
        var points = new[]
        {
            new InkPoint(0, 0),
            new InkPoint(5, 1),
            new InkPoint(10, 0),
        };

        var result = StrokeProcessor.Simplify(points, 0);

        Assert.Equal(3, result.Count);
    }

    [Fact]
    public void Resample_ProducesRequestedCountAndKeepsEndpoints()
    {
        var points = new[]
        {
            new InkPoint(0, 0),
            new InkPoint(30, 0),
            new InkPoint(60, 0),
        };

        var result = StrokeProcessor.Resample(points, 11);

        Assert.Equal(11, result.Count);
        Assert.Equal(0, result[0].X, 3);
        Assert.Equal(60, result[^1].X, 3);
        Assert.Equal(30, result[5].X, 1);
    }

    [Fact]
    public void Resample_DegenerateStroke_ReturnsSinglePoint()
    {
        var points = new[]
        {
            new InkPoint(5, 5),
            new InkPoint(5, 5),
            new InkPoint(5, 5),
        };

        var result = StrokeProcessor.Resample(points, 8);

        Assert.Single(result);
    }

    [Fact]
    public void Resample_InterpolatesPressure()
    {
        var points = new[]
        {
            new InkPoint(0, 0, 0f),
            new InkPoint(10, 0, 1f),
        };

        var result = StrokeProcessor.Resample(points, 3);

        Assert.Equal(3, result.Count);
        Assert.Equal(0f, result[0].Pressure, 3);
        Assert.Equal(0.5f, result[1].Pressure, 3);
        Assert.Equal(1f, result[2].Pressure, 3);
    }

    [Fact]
    public void GetBounds_CoversAllStrokes()
    {
        var strokes = new[]
        {
            TestData.HorizontalStroke(1, 0, 10, 20),
            TestData.HorizontalStroke(2, 50, 40, 30),
        };

        var bounds = StrokeProcessor.GetBounds(strokes);

        Assert.Equal(0, bounds.Left, 3);
        Assert.Equal(10, bounds.Top, 3);
        Assert.Equal(80, bounds.Right, 3);
        Assert.Equal(40, bounds.Bottom, 3);
    }

    [Fact]
    public void GetBounds_EmptyStrokes_ReturnsEmpty()
    {
        var bounds = StrokeProcessor.GetBounds(Array.Empty<InkStroke>());
        Assert.True(bounds.IsEmpty);
    }

    [Fact]
    public void SegmentIntoCharacters_SplitsByHorizontalGap()
    {
        var strokes = new[]
        {
            TestData.HorizontalStroke(1, 0, 0, 40),
            TestData.HorizontalStroke(2, 200, 0, 40),
        };

        var groups = StrokeProcessor.SegmentIntoCharacters(strokes, gapRatio: 0.45, minGap: 10);

        Assert.Equal(2, groups.Count);
        Assert.Single(groups[0].Strokes);
        Assert.Single(groups[1].Strokes);
        Assert.Equal(0, groups[0].Index);
        Assert.Equal(1, groups[1].Index);
    }

    [Fact]
    public void SegmentIntoCharacters_KeepsOverlappingStrokesTogether()
    {
        var strokes = new[]
        {
            TestData.HorizontalStroke(1, 0, 0, 40),
            TestData.HorizontalStroke(2, 5, 20, 30), // 与第一笔水平重叠
            TestData.HorizontalStroke(3, 200, 0, 40),
        };

        var groups = StrokeProcessor.SegmentIntoCharacters(strokes);

        Assert.Equal(2, groups.Count);
        Assert.Equal(2, groups[0].Strokes.Count);
        Assert.Single(groups[1].Strokes);
    }

    [Fact]
    public void SegmentIntoCharacters_EmptyInput_ReturnsEmpty()
    {
        Assert.Empty(StrokeProcessor.SegmentIntoCharacters(Array.Empty<InkStroke>()));
    }

    [Fact]
    public void PrepareForRecognition_DropsEmptyStrokesAndSimplifies()
    {
        var strokes = new[]
        {
            new InkStroke(1, Array.Empty<InkPoint>()),
            new InkStroke(2, new[] { new InkPoint(0, 0), new InkPoint(5, 0), new InkPoint(10, 0) }),
        };

        var result = StrokeProcessor.PrepareForRecognition(strokes);

        Assert.Single(result);
        Assert.Equal(2, result[0].Id);
        Assert.True(result[0].PointCount >= 2);
    }
}
