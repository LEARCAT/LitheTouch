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

    /// <summary>分桶前缀长度：码表前 4 位只有约 500 种，避免每次按键线性扫描全表。</summary>
    private const int BucketPrefixLength = 4;

    private static readonly Lazy<StrokeEngine> Default = new(LoadEmbedded, LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly StrokeItem[] _items;
    private readonly Dictionary<string, int[]> _buckets;

    private StrokeEngine(StrokeItem[] items, Dictionary<string, int[]> buckets)
    {
        _items = items;
        _buckets = buckets;
    }

    public static StrokeEngine Instance => Default.Value;

    public int EntryCount => _items.Length;

    public static StrokeEngine LoadEmbedded()
    {
        using var reader = InputData.OpenText("stroke/entries.txt.gz");
        return Load(reader);
    }

    public static StrokeEngine Load(TextReader reader)
    {
        NmCompat.ThrowIfNull(reader);

        var entries = new List<StrokeItem>();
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

            var count = Math.Max(1, frequency);
            // 把每次查询都要算的对数提前到加载时完成；运算顺序与原实现保持一致。
            var baseScore = (Math.Log10(1 + count) * 10) + (parts[0].Length == 1 ? 2 : 0);
            entries.Add(new StrokeItem(parts[0], code, count, baseScore));
        }

        var items = entries.ToArray();
        var bucketGroups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var index = 0; index < items.Length; index++)
        {
            var code = items[index].Code;
            var key = code.Length <= BucketPrefixLength ? code : code[..BucketPrefixLength];
            if (!bucketGroups.TryGetValue(key, out var list))
            {
                list = new List<int>();
                bucketGroups.Add(key, list);
            }

            list.Add(index);
        }

        var buckets = new Dictionary<string, int[]>(bucketGroups.Count, StringComparer.Ordinal);
        foreach (var pair in bucketGroups)
        {
            buckets.Add(pair.Key, pair.Value.ToArray());
        }

        return new StrokeEngine(items, buckets);
    }

    public StrokeQueryResult Query(string? code, int maxCandidates = 120)
    {
        var pattern = Normalize(code);
        maxCandidates = NmCompat.Clamp(maxCandidates, 1, 400);

        if (pattern.Length == 0)
        {
            return new StrokeQueryResult(string.Empty, Array.Empty<StrokeCandidate>(), "输入五笔画：1横 2竖 3撇 4点 5折，* 通配");
        }

        var matches = new List<(int Index, double Score)>();
        foreach (var bucketIndices in SelectBuckets(pattern))
        {
            for (var index = 0; index < bucketIndices.Length; index++)
            {
                var itemIndex = bucketIndices[index];
                ref readonly var item = ref _items[itemIndex];
                if (!MatchesPrefix(pattern, item.Code))
                {
                    continue;
                }

                var exact = pattern.Length == item.Code.Length;
                matches.Add((itemIndex, item.BaseScore + (exact ? 30 : 0)));
            }
        }

        if (matches.Count == 0)
        {
            return new StrokeQueryResult(pattern, Array.Empty<StrokeCandidate>(), "没有匹配的字，按 Esc 清空编码");
        }

        // 单笔画等短码会命中上万条，全量排序开销大；用大小 maxCandidates 的最小堆做精确 Top-K，
        // 只对最终保留的候选排序与归一化，结果与全量排序完全一致。
        var items = _items;
        var capacity = Math.Min(maxCandidates, matches.Count);
        var top = new (int Index, double Score)[capacity];
        var size = 0;
        for (var i = 0; i < matches.Count; i++)
        {
            var candidate = matches[i];
            if (size < capacity)
            {
                top[size] = candidate;
                SiftUp(top, size++, items);
            }
            else if (CompareBetter(candidate, top[0], items) < 0)
            {
                top[0] = candidate;
                SiftDown(top, size, items);
            }
        }

        Array.Sort(top, (left, right) => CompareBetter(left, right, items));

        var min = double.MaxValue;
        var max = double.MinValue;
        for (var index = 0; index < capacity; index++)
        {
            var score = top[index].Score;
            if (score < min)
            {
                min = score;
            }

            if (score > max)
            {
                max = score;
            }
        }

        var span = Math.Max(0.0001, max - min);
        var normalized = new StrokeCandidate[capacity];
        for (var index = 0; index < capacity; index++)
        {
            var (itemIndex, score) = top[index];
            ref readonly var item = ref items[itemIndex];
            normalized[index] = new StrokeCandidate(
                item.Text,
                item.Code,
                item.Frequency,
                Math.Round(0.35 + (0.65 * ((score - min) / span)), 4));
        }

        return new StrokeQueryResult(pattern, normalized, string.Empty);
    }

    /// <summary>
    /// 按前 4 位命中桶：无通配且长度足够时 O(1) 直查，否则只比较约 500 个桶键。
    /// </summary>
    private IEnumerable<int[]> SelectBuckets(string pattern)
    {
        if (pattern.Length >= BucketPrefixLength)
        {
            var key = pattern[..BucketPrefixLength];
            if (key.IndexOf('*') < 0)
            {
                return _buckets.TryGetValue(key, out var direct)
                    ? new[] { direct }
                    : Array.Empty<int[]>();
            }

            var exact = new List<int[]>();
            foreach (var pair in _buckets)
            {
                if (MatchesPrefix(key, pair.Key))
                {
                    exact.Add(pair.Value);
                }
            }

            return exact;
        }

        var shortMatches = new List<int[]>();
        foreach (var pair in _buckets)
        {
            if (MatchesPrefix(pattern, pair.Key))
            {
                shortMatches.Add(pair.Value);
            }
        }

        return shortMatches;
    }

    /// <summary>完整排序优先级：分数高、字数少、字典序小者优先。</summary>
    private static int CompareBetter(
        (int Index, double Score) left,
        (int Index, double Score) right,
        StrokeItem[] items)
    {
        var cmp = right.Score.CompareTo(left.Score);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = items[left.Index].Text.Length.CompareTo(items[right.Index].Text.Length);
        return cmp != 0 ? cmp : string.CompareOrdinal(items[left.Index].Text, items[right.Index].Text);
    }

    /// <summary>Top-K 最小堆：堆顶始终是当前保留集合中“最差”的候选。</summary>
    private static void SiftUp((int Index, double Score)[] heap, int index, StrokeItem[] items)
    {
        while (index > 0)
        {
            var parent = (index - 1) / 2;
            if (CompareBetter(heap[index], heap[parent], items) <= 0)
            {
                break;
            }

            (heap[index], heap[parent]) = (heap[parent], heap[index]);
            index = parent;
        }
    }

    private static void SiftDown((int Index, double Score)[] heap, int size, StrokeItem[] items)
    {
        var index = 0;
        while (true)
        {
            var left = (2 * index) + 1;
            if (left >= size)
            {
                break;
            }

            var worst = left;
            var right = left + 1;
            if (right < size && CompareBetter(heap[right], heap[left], items) > 0)
            {
                worst = right;
            }

            if (CompareBetter(heap[worst], heap[index], items) <= 0)
            {
                break;
            }

            (heap[index], heap[worst]) = (heap[worst], heap[index]);
            index = worst;
        }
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

    private readonly struct StrokeItem
    {
        public StrokeItem(string text, string code, int frequency, double baseScore)
        {
            Text = text;
            Code = code;
            Frequency = frequency;
            BaseScore = baseScore;
        }

        public string Text { get; }

        public string Code { get; }

        public int Frequency { get; }

        public double BaseScore { get; }
    }
}
