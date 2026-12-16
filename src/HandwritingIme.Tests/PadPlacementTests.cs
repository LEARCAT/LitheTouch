using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class PadPlacementTests
{
    private static readonly RectD FullHd = new(0, 0, 1920, 1080);

    [Fact]
    public void Compute_PlacesPanelRightAndBelowCursor()
    {
        var location = PadPlacement.Compute(100, 100, FullHd, 560, 300, 18);

        Assert.Equal(118, location.Left, 3);
        Assert.Equal(118, location.Top, 3);
    }

    [Fact]
    public void Compute_FlipsToLeftNearRightEdge()
    {
        var location = PadPlacement.Compute(1900, 100, FullHd, 560, 300, 18);

        Assert.Equal(1322, location.Left, 3);
        Assert.Equal(118, location.Top, 3);
    }

    [Fact]
    public void Compute_FlipsAboveNearBottomEdge()
    {
        var location = PadPlacement.Compute(100, 1000, FullHd, 560, 300, 18);

        Assert.Equal(118, location.Left, 3);
        Assert.Equal(682, location.Top, 3);
    }

    [Fact]
    public void Compute_ClampsWhenPanelLargerThanWorkingArea()
    {
        var smallArea = new RectD(0, 0, 400, 300);

        var location = PadPlacement.Compute(200, 150, smallArea, 560, 320, 18);

        Assert.Equal(0, location.Left, 3);
        Assert.Equal(0, location.Top, 3);
    }

    [Fact]
    public void Compute_SupportsNegativeCoordinatesOnSecondaryMonitor()
    {
        var leftMonitor = new RectD(-1920, 0, 1920, 1080);

        var location = PadPlacement.Compute(-1000, 100, leftMonitor, 560, 300, 18);

        Assert.Equal(-982, location.Left, 3);
        Assert.Equal(118, location.Top, 3);
    }

    [Fact]
    public void Compute_NegativeOffsetIsTreatedAsZero()
    {
        var location = PadPlacement.Compute(100, 100, FullHd, 560, 300, -50);

        Assert.Equal(100, location.Left, 3);
        Assert.Equal(100, location.Top, 3);
    }
}
