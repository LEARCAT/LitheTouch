using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 多行候选组合。Windows Ink 对每一"行"返回一组候选文本，这里做笛卡尔组合
/// （限制分支数），再交给 <see cref="CandidateRanker"/> 统一排序。
/// 与平台无关，可单元测试。
/// </summary>
public static class CandidateComposer
{
    private const string Source = "lines";

    /// <param name="lineCandidates">每一行的候选文本列表，按可信度从高到低。</param>
    /// <param name="maxCandidates">最终候选数量。</param>
    /// <param name="maxLines">参与组合的最大行数，超出的行只取首选文本拼接。</param>
    public static IReadOnlyList<RecognitionCandidate> ComposeLines(
        IReadOnlyList<IReadOnlyList<string>>? lineCandidates,
        int maxCandidates = CandidateRanker.DefaultMaxCandidates,
        int maxLines = 3)
    {
        if (lineCandidates is null || lineCandidates.Count == 0 || maxCandidates <= 0)
        {
            return Array.Empty<RecognitionCandidate>();
        }

        var lines = lineCandidates
            .Where(line => line is not null)
            .Select(line => line.Where(text => !string.IsNullOrWhiteSpace(text)).ToArray())
            .Where(line => line.Length > 0)
            .ToList();

        if (lines.Count == 0)
        {
            return Array.Empty<RecognitionCandidate>();
        }

        var branches = new List<(string Text, double Score)>
        {
            (string.Empty, 1.0),
        };

        // 每行保留的分支数，避免组合爆炸。
        var branchLimit = NmCompat.Clamp(maxCandidates, 4, 12);

        foreach (var line in lines.Take(Math.Max(1, maxLines)))
        {
            var next = new List<(string Text, double Score)>(branches.Count * line.Length);
            for (var i = 0; i < line.Length; i++)
            {
                var lineWeight = 1.0 / (1.0 + i);
                foreach (var branch in branches)
                {
                    next.Add((branch.Text + line[i], branch.Score * lineWeight));
                }
            }

            branches = next
                .OrderByDescending(x => x.Score)
                .Take(branchLimit)
                .ToList();
        }

        var suffix = string.Concat(lines.Skip(Math.Max(1, maxLines)).Select(line => line[0]));

        var candidates = branches.Select(branch => new RecognitionCandidate(branch.Text + suffix, branch.Score, Source));
        return CandidateRanker.Rank(candidates, maxCandidates);
    }
}
