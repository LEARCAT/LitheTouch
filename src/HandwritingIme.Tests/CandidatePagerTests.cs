using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class CandidatePagerTests
{
    [Theory]
    [InlineData(0, 8, 0)]
    [InlineData(1, 8, 1)]
    [InlineData(8, 8, 1)]
    [InlineData(9, 8, 2)]
    [InlineData(20, 8, 3)]
    public void PageCount_ComputesCeiling(int total, int pageSize, int expected)
    {
        Assert.Equal(expected, CandidatePager.PageCount(total, pageSize));
    }

    [Fact]
    public void Slice_ReturnsRequestedPage()
    {
        var items = Enumerable.Range(0, 20).ToArray();

        var page = CandidatePager.Slice(items, 1, 8, out var pageCount);

        Assert.Equal(3, pageCount);
        Assert.Equal(new[] { 8, 9, 10, 11, 12, 13, 14, 15 }, page);
    }

    [Fact]
    public void Slice_ClampsOutOfRangePage()
    {
        var items = Enumerable.Range(0, 10).ToArray();

        var page = CandidatePager.Slice(items, 99, 8, out var pageCount);

        Assert.Equal(2, pageCount);
        Assert.Equal(new[] { 8, 9 }, page);
    }

    [Fact]
    public void Slice_EmptyItems_ReturnsEmpty()
    {
        var page = CandidatePager.Slice(Array.Empty<int>(), 0, 8, out var pageCount);

        Assert.Empty(page);
        Assert.Equal(0, pageCount);
        Assert.Equal(0, CandidatePager.ClampPage(5, 0));
    }
}
