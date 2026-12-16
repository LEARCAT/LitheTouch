using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class CandidateRankerTests
{
    [Fact]
    public void Rank_OrdersByScoreAndAssignsRanks()
    {
        var candidates = new[]
        {
            new RecognitionCandidate("中", 0.2),
            new RecognitionCandidate("终", 0.9),
            new RecognitionCandidate("钟", 0.5),
        };

        var result = CandidateRanker.Rank(candidates, 3);

        Assert.Equal(new[] { "终", "钟", "中" }, result.Select(c => c.Text));
        Assert.Equal(new[] { 1, 2, 3 }, result.Select(c => c.Rank));
    }

    [Fact]
    public void Rank_TruncatesToMaxCandidates()
    {
        var candidates = Enumerable.Range(0, 10)
            .Select(i => new RecognitionCandidate($"字{i}", 1.0 - (i * 0.05)));

        var result = CandidateRanker.Rank(candidates, 4);

        Assert.Equal(4, result.Count);
    }

    [Fact]
    public void Rank_ZeroScores_FallsBackToPositionOrder()
    {
        var candidates = new[]
        {
            new RecognitionCandidate("甲"),
            new RecognitionCandidate("乙"),
            new RecognitionCandidate("丙"),
        };

        var result = CandidateRanker.Rank(candidates, 3);

        Assert.Equal(new[] { "甲", "乙", "丙" }, result.Select(c => c.Text));
    }

    [Fact]
    public void Rank_DeduplicatesWhitespaceVariants()
    {
        var candidates = new[]
        {
            new RecognitionCandidate("你 ", 0.8),
            new RecognitionCandidate("你", 0.6),
            new RecognitionCandidate("泥", 0.4),
        };

        var result = CandidateRanker.Rank(candidates, 5);

        Assert.Equal(2, result.Count);
        Assert.Equal("你", result[0].Text);
        Assert.Equal("泥", result[1].Text);
    }

    [Fact]
    public void Rank_IgnoresBlankCandidates()
    {
        var candidates = new[]
        {
            new RecognitionCandidate("  ", 0.9),
            new RecognitionCandidate("好", 0.3),
        };

        var result = CandidateRanker.Rank(candidates, 5);

        Assert.Single(result);
        Assert.Equal("好", result[0].Text);
    }

    [Fact]
    public void Rank_MaxCandidatesZero_ReturnsEmpty()
    {
        Assert.Empty(CandidateRanker.Rank(new[] { new RecognitionCandidate("好") }, 0));
    }

    [Fact]
    public void Merge_EarlierSourceWinsOnEqualScore()
    {
        var primary = new[] { new RecognitionCandidate("行", 0.7, "line") };
        var secondary = new[] { new RecognitionCandidate("形", 0.7, "char") };

        var result = CandidateRanker.Merge(new[] { primary, secondary }, 2);

        Assert.Equal("行", result[0].Text);
        Assert.Equal("形", result[1].Text);
    }

    [Fact]
    public void Merge_AgreementAcrossSourcesBoostsScore()
    {
        var primary = new[] { new RecognitionCandidate("好", 0.5), new RecognitionCandidate("如", 0.52) };
        var secondary = new[] { new RecognitionCandidate("好", 0.5) };

        var result = CandidateRanker.Merge(new[] { primary, secondary }, 2);

        // 虽然"如"的单次得分更高，但"好"在两个来源中一致，应排在前面。
        Assert.Equal("好", result[0].Text);
    }

    [Fact]
    public void Merge_ToleratesNullSources()
    {
        var result = CandidateRanker.Merge(new IReadOnlyList<RecognitionCandidate>?[]
        {
            null,
            new[] { new RecognitionCandidate("字", 0.5) },
        }!, 5);

        Assert.Single(result);
        Assert.Equal("字", result[0].Text);
    }

    [Fact]
    public void Merge_EmptyInput_ReturnsEmpty()
    {
        Assert.Empty(CandidateRanker.Merge(Array.Empty<IReadOnlyList<RecognitionCandidate>>(), 5));
    }

    [Theory]
    [InlineData("  你 好  ", "你 好")]
    [InlineData("你好\r\n世界", "你好 世界")]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("abc", "abc")]
    public void NormalizeText_CollapsesWhitespace(string? input, string expected)
    {
        Assert.Equal(expected, CandidateRanker.NormalizeText(input));
    }
}
