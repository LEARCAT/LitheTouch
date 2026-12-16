using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 音节切分器：把连续拼音字母切成合法音节。
///
/// 采用动态规划求最大概率路径：dp[i] 保存前缀 i 的前 K 条最优路径，
/// 转移代价为音节的一元对数概率（由词频统计得到）。输入末尾允许“半截音节”
/// （例如 nih → ni + h），从而支持前缀输入。
/// </summary>
public sealed class PinyinSyllabifier
{
    /// <summary>输入中最多保留的路径数（及时剪枝，避免组合爆炸）。</summary>
    public const int DefaultBeamWidth = 4;

    private const int MaxSyllableLength = 7;

    /// <summary>半截音节的对数概率惩罚，避免它压过完整音节。</summary>
    private const double PartialPenalty = 0.7;

    private readonly Dictionary<string, double> _logProbability;
    private readonly HashSet<string> _prefixes;
    private readonly Dictionary<string, double> _bestPrefixProbability;
    private readonly double _defaultLogProbability;

    public PinyinSyllabifier(IReadOnlyDictionary<string, long> syllableFrequencies)
    {
        NmCompat.ThrowIfNull(syllableFrequencies);

        _logProbability = new Dictionary<string, double>(StringComparer.Ordinal);
        _prefixes = new HashSet<string>(StringComparer.Ordinal);
        _bestPrefixProbability = new Dictionary<string, double>(StringComparer.Ordinal);

        var total = 0d;
        foreach (var pair in syllableFrequencies)
        {
            total += Math.Max(1, pair.Value);
        }

        if (total <= 0)
        {
            total = 1;
        }

        var minimum = double.MaxValue;
        foreach (var pair in syllableFrequencies)
        {
            var syllable = pair.Key;
            if (!IsValidSyllable(syllable))
            {
                continue;
            }

            var value = Math.Log(Math.Max(1, pair.Value) / total);
            _logProbability[syllable] = value;
            minimum = Math.Min(minimum, value);

            for (var length = 1; length < syllable.Length; length++)
            {
                _prefixes.Add(syllable[..length]);
            }
        }

        _defaultLogProbability = minimum == double.MaxValue ? -10 : minimum - 2;

        // 半截音节的得分取“以该前缀开头的音节里最大的概率”。
        foreach (var prefix in _prefixes)
        {
            var best = _defaultLogProbability;
            foreach (var pair in _logProbability)
            {
                if (pair.Key.StartsWith(prefix, StringComparison.Ordinal))
                {
                    best = Math.Max(best, pair.Value);
                }
            }

            _bestPrefixProbability[prefix] = best;
        }
    }

    public int SyllableCount => _logProbability.Count;

    /// <summary>
    /// 切分输入。返回按概率降序的若干条路径（包含末尾半截音节的路径）。
    /// 空输入或含非法字符时返回空列表。
    /// </summary>
    public IReadOnlyList<SyllableSegmentation> Segment(string? input, int maxResults = 6, int beamWidth = DefaultBeamWidth)
    {
        var text = Normalize(input);
        if (text.Length == 0 || !IsSegmentable(text))
        {
            return Array.Empty<SyllableSegmentation>();
        }

        beamWidth = NmCompat.Clamp(beamWidth, 1, 32);
        var states = new List<Path>[text.Length + 1];
        for (var index = 0; index < states.Length; index++)
        {
            states[index] = new List<Path>();
        }

        states[0].Add(new Path(0, new List<SyllableSegment>(), 0));

        var terminals = new List<SyllableSegmentation>();

        for (var position = 0; position < text.Length; position++)
        {
            if (states[position].Count == 0)
            {
                continue;
            }

            // 撇号是显式分隔符：不消耗字母，直接传递状态。
            if (text[position] == '\'')
            {
                foreach (var path in states[position])
                {
                    states[position + 1].Add(path);
                }

                Trim(states[position + 1], beamWidth);
                continue;
            }

            foreach (var path in states[position])
            {
                var maxLength = Math.Min(MaxSyllableLength, text.Length - position);
                for (var length = 1; length <= maxLength; length++)
                {
                    var candidate = text.Substring(position, length);
                    if (candidate.Contains('\''))
                    {
                        break;
                    }

                    if (_logProbability.TryGetValue(candidate, out var score))
                    {
                        states[position + length].Add(path.Append(candidate, false, score));
                    }
                }
            }

            for (var index = 1; index <= Math.Min(MaxSyllableLength, text.Length - position); index++)
            {
                if (states[position + index].Count > 0)
                {
                    Trim(states[position + index], beamWidth);
                }
            }
        }

        // 完整路径（输入恰好结束在音节边界）。
        foreach (var path in states[text.Length])
        {
            terminals.Add(new SyllableSegmentation(path.Segments, path.Score));
        }

        // 半截音节：从任意位置截到末尾，且剩余部分是某个合法音节的前缀。
        for (var position = 0; position < text.Length; position++)
        {
            if (states[position].Count == 0)
            {
                continue;
            }

            var remainder = text[position..];
            if (remainder.Length == 0 || remainder.Contains('\''))
            {
                continue;
            }

            var isPrefix = _prefixes.Contains(remainder) || _logProbability.ContainsKey(remainder);
            if (!isPrefix)
            {
                continue;
            }

            var prefixScore = _bestPrefixProbability.TryGetValue(remainder, out var value)
                ? value
                : _defaultLogProbability;

            foreach (var path in states[position])
            {
                terminals.Add(new SyllableSegmentation(
                    path.Append(remainder, true, prefixScore - PartialPenalty).Segments,
                    path.Score + prefixScore - PartialPenalty));
            }
        }

        return terminals
            .GroupBy(item => (item.Display, item.HasPartial))
            .Select(group => group.OrderByDescending(item => item.Score).First())
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Segments.Count)
            .ThenBy(item => item.Display, StringComparer.Ordinal)
            .Take(Math.Max(1, maxResults))
            .ToArray();
    }

    /// <summary>把输入规范化为小写字母 + 撇号；其余字符丢弃。</summary>
    public static string Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(input.Length);
        foreach (var raw in input)
        {
            var character = char.ToLowerInvariant(raw);
            if (character is >= 'a' and <= 'z')
            {
                builder.Append(character);
            }
            else if (character is '\'' or '’')
            {
                // 避免连续撇号。
                if (builder.Length > 0 && builder[^1] != '\'')
                {
                    builder.Append('\'');
                }
            }
        }

        return builder.Length > 0 && builder[^1] == '\'' ? builder.ToString(0, builder.Length - 1) : builder.ToString();
    }

    private static bool IsSegmentable(string text)
    {
        foreach (var character in text)
        {
            if (character != '\'' && character is not (>= 'a' and <= 'z'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidSyllable(string syllable)
        => syllable.Length is > 0 and <= MaxSyllableLength && syllable.All(character => character is >= 'a' and <= 'z');

    private static void Trim(List<Path> paths, int beamWidth)
    {
        if (paths.Count <= beamWidth)
        {
            return;
        }

        paths.Sort((left, right) => right.Score.CompareTo(left.Score));
        paths.RemoveRange(beamWidth, paths.Count - beamWidth);
    }

    private sealed class Path
    {
        public Path(int position, List<SyllableSegment> segments, double score)
        {
            Position = position;
            Segments = segments;
            Score = score;
        }

        public int Position { get; }

        public List<SyllableSegment> Segments { get; }

        public double Score { get; }

        public Path Append(string syllable, bool partial, double score)
        {
            var segments = new List<SyllableSegment>(Segments.Count + 1);
            segments.AddRange(Segments);
            segments.Add(new SyllableSegment(syllable, partial));
            return new Path(Position + syllable.Length, segments, Score + score);
        }
    }
}
