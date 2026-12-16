using System.Text;

namespace HandwritingIme.Core.Services;

/// <summary>笔画候选。</summary>
public sealed record StrokeCandidate(string Text, string Code, int Frequency, double Score);

/// <summary>一次笔画查询结果。</summary>
public sealed record StrokeQueryResult(
    string CodeDisplay,
    IReadOnlyList<StrokeCandidate> Candidates,
    string Hint)
{
    public bool HasCandidates => Candidates.Count > 0;
}

/// <summary>
/// 五笔画输入引擎。编码：1 横、2 竖、3 撇、4 点/捺、5 折，*（或 ? / 0）为通配。
/// 单字与词组共用同一份码表，词组编码为各字编码直接相连。
/// </summary>
public sealed class StrokeEngine
{
    public const int MaxCodeLength = 32;

    private static readonly Lazy<StrokeEngine> Default = new(LoadEmbedded, LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly List<StrokeCandidate> _entries;

    private StrokeEngine(List<StrokeCandidate> entries)
    {
        _entries = entries;
    }

    public static StrokeEngine Instance => Default.Value;

    public int EntryCount => _entries.Count;

    public static StrokeEngine LoadEmbedded()
    {
        using var reader = InputData.OpenText("stroke/entries.txt.gz");
        return Load(reader);
    }

    public static StrokeEngine Load(TextReader reader)
    {
        NmCompat.ThrowIfNull(reader);

        var entries = new List<StrokeCandidate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var parts = line.Split('\t');
            if (parts.Length < 3 || parts[0].Length == 0 || !int.TryParse(parts[1], out var frequency))
            {
                continue;
            }

            var code = Normalize(parts[2]);
            if (code.Length == 0 || code.Contains('*') || !seen.Add(parts[0]))
            {
                continue;
            }

            entries.Add(new StrokeCandidate(parts[0], code, Math.Max(1, frequency), 0));
        }

        return new StrokeEngine(entries);
    }

    public StrokeQueryResult Query(string? code, int maxCandidates = 120)
    {
        var pattern = Normalize(code);
        maxCandidates = NmCompat.Clamp(maxCandidates, 1, 400);

        if (pattern.Length == 0)
        {
            return new StrokeQueryResult(string.Empty, Array.Empty<StrokeCandidate>(), "输入五笔画：1横 2竖 3撇 4点 5折，* 通配");
        }

        var matches = new List<StrokeCandidate>();
        foreach (var entry in _entries)
        {
            if (!MatchesPrefix(pattern, entry.Code))
            {
                continue;
            }

            var exact = pattern.Length == entry.Code.Length;
            var score = (Math.Log10(1 + entry.Frequency) * 10)
                + (exact ? 30 : 0)
                + (entry.Text.Length == 1 ? 2 : 0);

            matches.Add(entry with { Score = score });
        }

        if (matches.Count == 0)
        {
            return new StrokeQueryResult(pattern, Array.Empty<StrokeCandidate>(), "没有匹配的字，按 Esc 清空编码");
        }

        var ordered = matches
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Text.Length)
            .ThenBy(item => item.Text, StringComparer.Ordinal)
            .Take(maxCandidates)
            .ToArray();

        var max = ordered.Max(item => item.Score);
        var min = ordered.Min(item => item.Score);
        var span = Math.Max(0.0001, max - min);
        var normalized = ordered
            .Select(item => item with
            {
                Score = Math.Round(0.35 + (0.65 * ((item.Score - min) / span)), 4),
            })
            .ToArray();

        return new StrokeQueryResult(pattern, normalized, string.Empty);
    }

    /// <summary>规范化编码：保留 1-5，* ? 0 统一成通配符，其余字符丢弃。</summary>
    public static string Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(code.Length, MaxCodeLength));
        foreach (var character in code)
        {
            if (builder.Length >= MaxCodeLength)
            {
                break;
            }

            if (character is >= '1' and <= '5')
            {
                builder.Append(character);
            }
            else if (character is '*' or '?' or '0' or '０')
            {
                builder.Append('*');
            }
        }

        return builder.ToString();
    }

    /// <summary>判断 pattern（可含通配）是否是 code 的前缀。</summary>
    public static bool MatchesPrefix(string pattern, string code)
    {
        if (pattern.Length > code.Length)
        {
            return false;
        }

        for (var index = 0; index < pattern.Length; index++)
        {
            if (pattern[index] != '*' && pattern[index] != code[index])
            {
                return false;
            }
        }

        return true;
    }
}
