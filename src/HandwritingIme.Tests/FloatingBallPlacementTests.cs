using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class FloatingBallPlacementTests
{
    private static readonly RectD Primary = new(0, 0, 1920, 1080);

    [Fact]
    public void Resolve_SnapsToRightEdgeNearby()
    {
        var position = FloatingBallPlacement.Resolve(1920 - 60, 400, 56, Primary, snapThreshold: 24, margin: 6);

        Assert.Equal(BallDockEdge.Right, position.Edge);
        Assert.Equal(1920 - 56 - 6, position.Left, 3);
        Assert.Equal(400, position.Top, 3);
    }

    [Fact]
    public void Resolve_SnapsToLeftEdgeNearby()
    {
        var position = FloatingBallPlacement.Resolve(10, 300, 56, Primary);

        Assert.Equal(BallDockEdge.Left, position.Edge);
        Assert.Equal(6, position.Left, 3);
    }

    [Fact]
    public void Resolve_DoesNotSnapWhenFarFromEdges()
    {
        var position = FloatingBallPlacement.Resolve(800, 500, 56, Primary);

        Assert.Equal(BallDockEdge.None, position.Edge);
        Assert.Equal(800, position.Left, 3);
        Assert.Equal(500, position.Top, 3);
    }

    [Fact]
    public void Resolve_ClampsInsideNegativeCoordinateMonitor()
    {
        var leftMonitor = new RectD(-1920, 0, 1920, 1080);

        var position = FloatingBallPlacement.Resolve(-1900, 500, 56, leftMonitor);

        Assert.Equal(BallDockEdge.Left, position.Edge);
        Assert.Equal(-1914, position.Left, 3);
        Assert.True(position.Left >= leftMonitor.Left);
    }

    [Fact]
    public void Resolve_ClampsWhenDraggedOutsideWorkArea()
    {
        var position = FloatingBallPlacement.Resolve(5000, 5000, 56, Primary);

        Assert.True(position.Left <= Primary.Right - 56);
        Assert.True(position.Top <= Primary.Bottom - 56);
        Assert.True(position.Left >= Primary.Left);
        Assert.True(position.Top >= Primary.Top);
    }

    [Fact]
    public void DefaultPosition_IsRightEdgeVerticallyCentered()
    {
        var position = FloatingBallPlacement.DefaultPosition(56, Primary);

        Assert.Equal(BallDockEdge.Right, position.Edge);
        Assert.Equal(1920 - 56 - 6, position.Left, 3);
        Assert.Equal((1080 - 56) / 2d, position.Top, 3);
    }

    [Fact]
    public void Restore_WithoutSavedPosition_FallsBackToDefault()
    {
        var position = FloatingBallPlacement.Restore(null, null, 56, Primary);

        Assert.Equal(BallDockEdge.Right, position.Edge);
        Assert.Equal(FloatingBallPlacement.DefaultPosition(56, Primary).Top, position.Top, 3);
    }

    [Fact]
    public void Restore_KeepsSavedPosition()
    {
        var position = FloatingBallPlacement.Restore(400, 300, 56, Primary);

        Assert.Equal(400, position.Left, 3);
        Assert.Equal(300, position.Top, 3);
    }

    [Fact]
    public void Restore_PositionFromRemovedMonitor_FallsBackToDefault()
    {
        var position = FloatingBallPlacement.Restore(-1600, 200, 56, Primary);

        Assert.Equal(BallDockEdge.Right, position.Edge);
        Assert.Equal(FloatingBallPlacement.DefaultPosition(56, Primary).Left, position.Left, 3);
    }

    [Fact]
    public void Restore_PartiallyOffscreenPosition_IsClamped()
    {
        var position = FloatingBallPlacement.Restore(1900, 1070, 56, Primary);

        Assert.Equal(1920 - 56, position.Left, 3);
        Assert.Equal(1080 - 56, position.Top, 3);
    }
}
