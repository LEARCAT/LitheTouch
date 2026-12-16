using System.Text;
using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 候选合并与排序。多个识别来源（整行识别、逐字识别、不同后端）的结果在这里按文本去重、
/// 加权合并、稳定排序，最终截断到 N 个并写入 <see cref="RecognitionCandidate.Rank"/>。
/// </summary>
public static class CandidateRanker
{
    public const int DefaultMaxCandidates = 8;

    /// <summary>来源越靠后权重越低：weight = 1 / (1 + decay * sourceIndex)。</summary>
    private const double SourceWeightDecay = 0.3;

    /// <summary>同一个候选在多个来源中重复出现时给予的少量加成。</summary>
    private const double AgreementBonus = 0.04;

    /// <summary>候选自带 Score 全为 0 时，按位置退化为 1 / (1 + 0.5 * position)。</summary>
    private const double PositionFallbackDecay = 0.5;

    /// <summary>单来源排序。</summary>
    public static IReadOnlyList<RecognitionCandidate> Rank(
        IEnumerable<RecognitionCandidate> candidates,
        int maxCandidates = DefaultMaxCandidates)
    {
        NmCompat.ThrowIfNull(candidates);

        return Merge(new[] { candidates.ToArray() }, maxCandidates);
    }

    /// <summary>多来源合并排序。sources 的先后顺序代表可信度（越靠前越可信）。</summary>
    public static IReadOnlyList<RecognitionCandidate> Merge(
        IEnumerable<IReadOnlyList<RecognitionCandidate>> sources,
        int maxCandidates = DefaultMaxCandidates)
    {
        NmCompat.ThrowIfNull(sources);

        if (maxCandidates <= 0)
        {
            return Array.Empty<RecognitionCandidate>();
        }

        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var order = 0;
        var sourceIndex = 0;

        foreach (var source in sources)
        {
            if (source is not null)
            {
                var weight = 1.0 / (1.0 + (SourceWeightDecay * sourceIndex));
                var position = 0;

                foreach (var candidate in source)
                {
                    if (candidate is null)
                    {
                        position++;
                        continue;
                    }

                    var text = NormalizeText(candidate.Text);
                    order++;

                    if (text.Length == 0)
                    {
                        position++;
                        continue;
                    }

                    var baseScore = candidate.Score > 0
                        ? Math.Min(candidate.Score, 1.0)
                        : PositionFallback(position);
                    var weighted = baseScore * weight;

                    if (entries.TryGetValue(text, out var entry))
                    {
                        entry.Occurrences++;
                        if (weighted > entry.BestScore)
                        {
                            entry.BestScore = weighted;
                            entry.Source = candidate.Source;
                        }
                    }
                    else
                    {
                        entries[text] = new Entry(text, weighted, order, candidate.Source);
                    }

                    position++;
                }
            }

            sourceIndex++;
        }

        // 直接在 Entry 上排序，避免为每项再分配一个匿名包装对象。
        var scored = entries.Values.ToArray();
        foreach (var entry in scored)
        {
            entry.AgreedScore = entry.BestScore + (AgreementBonus * (entry.Occurrences - 1));
        }

        Array.Sort(scored, static (left, right) =>
        {
            var byScore = right.AgreedScore.CompareTo(left.AgreedScore);
            if (byScore != 0)
            {
                return byScore;
            }

            var byOrder = left.FirstOrder.CompareTo(right.FirstOrder);
            return byOrder != 0
                ? byOrder
                : StringComparer.Ordinal.Compare(left.Text, right.Text);
        });

        var take = Math.Min(maxCandidates, scored.Length);
        var result = new RecognitionCandidate[take];
        for (var i = 0; i < take; i++)
        {
            var entry = scored[i];
            result[i] = new RecognitionCandidate(
                entry.Text,
                Math.Round(Math.Min(entry.AgreedScore, 1.5), 4),
                entry.Source) { Rank = i + 1 };
        }

        return result;
    }

    /// <summary>
    /// 归一化候选文本：去掉首尾空白，把内部连续空白（含换行）折叠成单个空格。
    /// 用于候选去重，避免 "你 " 与 "你" 被当成两个候选。
    /// </summary>
    public static string NormalizeText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        // 绝大多数候选是单个词/字，不含任何空白：直接返回原串，省去 StringBuilder 分配与逐字符遍历。
        var hasWhitespace = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                hasWhitespace = true;
                break;
            }
        }

        if (!hasWhitespace)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        var pendingSpace = false;

        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(ch);
        }

        return builder.ToString();
    }

    private static double PositionFallback(int position)
        => 1.0 / (1.0 + (PositionFallbackDecay * position));

    private sealed class Entry
    {
        public Entry(string text, double bestScore, int firstOrder, string source)
        {
            Text = text;
            BestScore = bestScore;
            FirstOrder = firstOrder;
            Source = source;
        }

        public string Text { get; }

        public double BestScore { get; set; }

        public int FirstOrder { get; }

        public int Occurrences { get; set; } = 1;

        public string Source { get; set; }

        public double AgreedScore { get; set; }
    }
}
