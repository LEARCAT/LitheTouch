using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>T9 数字到字母的映射（与手机九键一致）。</summary>
public static class T9Map
{
    private static readonly string[] LetterGroups = ["abc", "def", "ghi", "jkl", "mno", "pqrs", "tuv", "wxyz"];

    /// <summary>字母所属的数字键；非 a-z 返回 '\0'。</summary>
    public static char ToDigit(char letter)
    {
        var lower = char.ToLowerInvariant(letter);
        if (lower is < 'a' or > 'z')
        {
            return '\0';
        }

        var digits = "22233344455566677778889999";
        return digits[lower - 'a'];
    }

    /// <summary>把拼音字母串转换成数字串（非法字符直接丢弃）。</summary>
    public static string ToDigits(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var character in text)
        {
            var digit = ToDigit(character);
            if (digit != '\0')
            {
                builder.Append(digit);
            }
        }

        return builder.ToString();
    }

    /// <summary>某个数字键上的字母组，例如 7 → pqrs。</summary>
    public static string LettersOf(char digit)
    {
        var index = digit - '2';
        return index >= 0 && index < LetterGroups.Length ? LetterGroups[index] : string.Empty;
    }
}

/// <summary>一条 T9 数字串的拼音展开（可能来自完整音节，也可能是末尾半截音节）。</summary>
public sealed record T9Expansion(string Pinyin, string Display, double Score, bool IsPartial);

/// <summary>九键拼音查询结果：候选直接复用拼音候选模型。</summary>
public sealed class T9QueryResult
{
    public T9QueryResult(
        string digits,
        string codeDisplay,
        IReadOnlyList<PinyinCandidate> candidates,
        string hint,
        IReadOnlyList<T9Expansion> expansions)
    {
        Digits = digits;
        CodeDisplay = codeDisplay;
        Candidates = candidates;
        Hint = hint;
        Expansions = expansions;
    }

    public string Digits { get; }

    public string CodeDisplay { get; }

    public IReadOnlyList<PinyinCandidate> Candidates { get; }

    public string Hint { get; }

    public IReadOnlyList<T9Expansion> Expansions { get; }

    public bool HasCandidates => Candidates.Count > 0;
}

/// <summary>
/// 九键（T9）拼音：数字串 → 可能的音节组合 → 现有拼音引擎查询词库。
///
/// 关键点：一个数字序列通常对应多个音节组合（94264 既可以是 xiang，也可以是 zhang / xiao…），
/// 这里先用音节数字表做 DP 切分（含末尾半截音节，支持前缀输入），再逐条交给
/// <see cref="PinyinEngine"/> 复用已有的词频排序与用户词频加成，最后按展开可信度合并。
/// 纯逻辑，可在 Linux 上单测。
/// </summary>
public sealed class T9PinyinEngine
{
    private const int BeamWidth = 8;
    private const int MaxExpansions = 12;
    private const int MaxDigitsPerSyllable = 7;
    private const int MaxInputLength = 24;

    private readonly PinyinEngine _pinyin;
    private readonly Dictionary<string, List<(string Syllable, double Score)>> _exact = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(string Syllable, double Score)>> _prefix = new(StringComparer.Ordinal);

    public T9PinyinEngine(PinyinEngine pinyin, IReadOnlyDictionary<string, long> syllableFrequencies)
    {
        _pinyin = pinyin ?? throw new ArgumentNullException(nameof(pinyin));
        NmCompat.ThrowIfNull(syllableFrequencies);

        var total = 0d;
        foreach (var pair in syllableFrequencies)
        {
            total += Math.Max(1, pair.Value);
        }

        if (total <= 0)
        {
            total = 1;
        }

        foreach (var pair in syllableFrequencies)
        {
            var syllable = pair.Key;
            var digits = T9Map.ToDigits(syllable);
            if (digits.Length == 0 || digits.Length != syllable.Length)
            {
                continue;
            }

            var score = Math.Log(Math.Max(1, pair.Value) / total);
            Add(_exact, digits, syllable, score);

            for (var length = 1; length < digits.Length; length++)
            {
                Add(_prefix, digits[..length], syllable, score);
            }
        }

        foreach (var list in _exact.Values)
        {
            list.Sort((left, right) => right.Score.CompareTo(left.Score));
        }

        foreach (var list in _prefix.Values)
        {
            list.Sort((left, right) => right.Score.CompareTo(left.Score));
        }
    }

    public int SyllableCount => _exact.Count;

    public T9QueryResult Query(string? digits, int maxCandidates = 120)
        => QueryCore(digits, maxCandidates, Array.Empty<int>());

    /// <summary>拼音「分词」后的 9 键查询：在指定数字位置强制切分音节（xi'an → 西安）。</summary>
    public T9QueryResult QueryWithBreaks(string? digits, int maxCandidates = 120)
    {
        var normalized = NormalizeWithBreaks(digits, out var breaks);
        return QueryCore(normalized, maxCandidates, breaks);
    }

    private T9QueryResult QueryCore(string? digits, int maxCandidates, int[] forcedBreaks)
    {
        maxCandidates = NmCompat.Clamp(maxCandidates, 1, 400);
        var normalized = Normalize(digits);

        if (normalized.Length == 0)
        {
            return new T9QueryResult(
                string.Empty,
                string.Empty,
                Array.Empty<PinyinCandidate>(),
                "九键输入：2=abc 3=def 4=ghi 5=jkl 6=mno 7=pqrs 8=tuv 9=wxyz",
                Array.Empty<T9Expansion>());
        }

        var expansions = BuildExpansions(normalized, forcedBreaks);
        if (expansions.Count == 0)
        {
            return new T9QueryResult(
                normalized,
                normalized,
                Array.Empty<PinyinCandidate>(),
                "这个数字串没有对应的拼音，退格修改或按 Esc 清空",
                Array.Empty<T9Expansion>());
        }

        // 展开顺序不能只看音节单字频：han 可能比 hao 常见，但 64426 真正该出的是“你好”。
        // 因此先让拼音引擎跑一遍每条展开，用词库里实际命中的词条频次给展开打分并重排。
        var ranked = new List<ExpansionQuery>(expansions.Count);
        foreach (var expansion in expansions)
        {
            // 有强制分节时必须把撇号传给拼音引擎，否则 xi'an 会被重新解析成 xian（先），
            // 分词键就失去意义；无分节时保持原有行为。
            var queryText = forcedBreaks.Length > 0 ? expansion.Display : expansion.Pinyin;
            var result = _pinyin.Query(queryText, maxCandidates);
            var quality = result.Candidates.Count == 0
                ? double.NegativeInfinity
                : result.Candidates
                    .Take(5)
                    .Max(item => Math.Log10(1 + Math.Max(1, item.Frequency)) + (item.Score * 2));
            ranked.Add(new ExpansionQuery(expansion, result, quality, expansion.Score));
        }

        ranked.Sort((left, right) =>
        {
            var byQuality = right.Quality.CompareTo(left.Quality);
            return byQuality != 0 ? byQuality : right.BaseScore.CompareTo(left.BaseScore);
        });

        var candidates = new Dictionary<string, PinyinCandidate>(StringComparer.Ordinal);
        var candidateDisplays = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < ranked.Count; index++)
        {
            var entry = ranked[index];
            var bonus = 0.06 * (ranked.Count - index);

            foreach (var candidate in entry.Result.Candidates)
            {
                // 绝对词频不能再被每条展开各自的归一化吃掉，否则“蜜柑”会压过“你好”。
                var frequencyBoost = Math.Log10(1 + Math.Max(1, candidate.Frequency)) / 10d;
                var score = candidate.Score + bonus + frequencyBoost;
                if (candidates.TryGetValue(candidate.Text, out var existing) && existing.Score >= score)
                {
                    continue;
                }

                candidates[candidate.Text] = candidate with { Score = score };
                // 普通九键用拼音引擎自己的规范切分显示（nihao → ni'hao），
                // 避免 ni'ha'o 这种把 ha+o 也当成合法音节的展开写法泄漏到界面；
                // 用户按了分词键时要保留他指定的切分位置。
                candidateDisplays[candidate.Text] = forcedBreaks.Length > 0
                    ? entry.Expansion.Display
                    : entry.Result.CodeDisplay;
            }
        }

        if (candidates.Count == 0)
        {
            return new T9QueryResult(
                normalized,
                BuildCodeDisplay(normalized, ranked),
                Array.Empty<PinyinCandidate>(),
                "没有匹配的候选，按 Esc 清空",
                ranked.Select(item => item.Expansion).ToArray());
        }

        var ordered = candidates.Values
            .OrderByDescending(item => item.Score)
            .ThenByDescending(item => item.Frequency)
            .ThenBy(item => item.Text, StringComparer.Ordinal)
            .Take(maxCandidates)
            .ToArray();

        var min = double.MaxValue;
        var max = double.MinValue;
        foreach (var item in ordered)
        {
            if (item.Score < min)
            {
                min = item.Score;
            }

            if (item.Score > max)
            {
                max = item.Score;
            }
        }

        var span = Math.Max(0.0001, max - min);
        var normalizedCandidates = ordered
            .Select(item => item with
            {
                Score = Math.Round(0.35 + (0.65 * ((item.Score - min) / span)), 4),
            })
            .ToArray();

        // 编码显示跟随最终排第一的候选，而不是一开始音节频最高的展开。
        var bestDisplay = ordered.Length > 0 && candidateDisplays.TryGetValue(ordered[0].Text, out var display)
            ? display
            : forcedBreaks.Length > 0
                ? ranked[0].Expansion.Display
                : ranked[0].Result.CodeDisplay;
        return new T9QueryResult(
            normalized,
            BuildCodeDisplay(normalized, bestDisplay),
            normalizedCandidates,
            string.Empty,
            ranked.Select(item => item.Expansion).ToArray());
    }

    /// <summary>保留 2-9，其余字符（0、1、空格、标点）丢弃，并限制长度。</summary>
    public static string Normalize(string? digits)
    {
        if (string.IsNullOrWhiteSpace(digits))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(Math.Min(digits.Length, MaxInputLength));
        foreach (var character in digits)
        {
            if (character is >= '2' and <= '9')
            {
                builder.Append(character);
                if (builder.Length >= MaxInputLength)
                {
                    break;
                }
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// 带显式分节的规范化：保留 2-9 与 9 键「分词」键插入的撇号。
    /// 返回的 <paramref name="breaks"/> 是每个撇号前的数字个数（即强制音节边界）。
    /// 例如 94'26 → digits=9426, breaks=[2]，对应 xi'an。
    /// </summary>
    public static string NormalizeWithBreaks(string? digits, out int[] breaks)
    {
        var normalized = new System.Text.StringBuilder(Math.Min(digits?.Length ?? 0, MaxInputLength));
        var positions = new List<int>();
        foreach (var character in digits ?? string.Empty)
        {
            if (character is >= '2' and <= '9')
            {
                normalized.Append(character);
            }
            else if (character is '\'' or '’' && normalized.Length > 0 && !positions.Contains(normalized.Length))
            {
                // 只允许合法边界（前面已有数字），且不与末尾相邻。
                positions.Add(normalized.Length);
            }
        }

        breaks = positions.ToArray();
        return normalized.ToString();
    }

    private IReadOnlyList<T9Expansion> BuildExpansions(string digits, int[]? forcedBreaks = null)
    {
        var boundaries = forcedBreaks is { Length: > 0 }
            ? new HashSet<int>(forcedBreaks)
            : null;
        var states = new List<Path>[digits.Length + 1];
        for (var index = 0; index < states.Length; index++)
        {
            states[index] = new List<Path>();
        }

        states[0].Add(Path.Empty);

        for (var position = 0; position < digits.Length; position++)
        {
            if (states[position].Count == 0)
            {
                continue;
            }

            var maxLength = Math.Min(MaxDigitsPerSyllable, digits.Length - position);
            for (var length = 1; length <= maxLength; length++)
            {
                // 分词键指定的边界处必须断音节：跨越边界的候选直接丢弃。
                if (boundaries is not null && HasBoundaryInside(position, position + length, boundaries))
                {
                    continue;
                }

                // 如果起点正好是强制边界，那么这一段必须结束在下一个边界（或末尾）。
                if (boundaries is not null && boundaries.Contains(position)
                    && position + length < digits.Length && !boundaries.Contains(position + length))
                {
                    continue;
                }

                var key = digits.Substring(position, length);
                if (!_exact.TryGetValue(key, out var syllables))
                {
                    continue;
                }

                foreach (var path in states[position])
                {
                    foreach (var (syllable, score) in syllables)
                    {
                        states[position + length].Add(path.Append(syllable, score));
                    }
                }

                Trim(states[position + length]);
            }
        }

        var expansions = new Dictionary<string, T9Expansion>(StringComparer.Ordinal);

        foreach (var path in states[digits.Length])
        {
            AddExpansion(expansions, path, partial: false);
        }

        // 末尾半截音节：9 可能是 w / x / y / z，取词库里所有以该数字串开头的音节的字母前缀。
        for (var position = 0; position < digits.Length; position++)
        {
            if (states[position].Count == 0)
            {
                continue;
            }

            var tail = digits[position..];
            if (!_prefix.TryGetValue(tail, out var syllables))
            {
                continue;
            }

            // 强制边界之后的内容不能当作前一个音节的半截尾巴。
            if (boundaries is not null && HasBoundaryInside(position, digits.Length, boundaries))
            {
                continue;
            }

            foreach (var path in states[position])
            {
                foreach (var (syllable, score) in syllables)
                {
                    if (syllable.Length < tail.Length)
                    {
                        continue;
                    }

                    var prefix = syllable[..tail.Length];
                    AddExpansion(expansions, path.Append(prefix, score), partial: true);
                }
            }
        }

        return expansions.Values
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Pinyin, StringComparer.Ordinal)
            .Take(MaxExpansions)
            .ToArray();
    }

    /// <summary>开区间 (start, end) 内是否存在强制边界；边界处必须断开音节。</summary>
    private static bool HasBoundaryInside(int start, int end, HashSet<int> boundaries)
    {
        foreach (var boundary in boundaries)
        {
            if (boundary > start && boundary < end)
            {
                return true;
            }
        }

        return false;
    }

    private static void AddExpansion(
        Dictionary<string, T9Expansion> expansions,
        Path path,
        bool partial)
    {
        if (path.Segments.Count == 0)
        {
            return;
        }

        var pinyin = string.Concat(path.Segments);
        if (pinyin.Length == 0)
        {
            return;
        }

        var display = string.Join("'", path.Segments);
        var score = path.Score;

        if (expansions.TryGetValue(pinyin, out var existing) && existing.Score >= score && existing.IsPartial == partial)
        {
            return;
        }

        expansions[pinyin] = new T9Expansion(pinyin, display, score, partial);
    }

    private static void Trim(List<Path> paths)
    {
        if (paths.Count <= BeamWidth)
        {
            return;
        }

        paths.Sort((left, right) => right.Score.CompareTo(left.Score));
        paths.RemoveRange(BeamWidth, paths.Count - BeamWidth);
    }

    private static void Add(
        Dictionary<string, List<(string Syllable, double Score)>> map,
        string key,
        string syllable,
        double score)
    {
        if (!map.TryGetValue(key, out var list))
        {
            list = new List<(string Syllable, double Score)>();
            map[key] = list;
        }

        list.Add((syllable, score));
    }

    private static string BuildCodeDisplay(string digits, IReadOnlyList<ExpansionQuery> ranked)
    {
        return ranked.Count == 0 ? digits : $"{digits} · {ranked[0].Expansion.Display}";
    }

    private static string BuildCodeDisplay(string digits, string display)
    {
        return string.IsNullOrEmpty(display) ? digits : $"{digits} · {display}";
    }

    private sealed record ExpansionQuery(
        T9Expansion Expansion,
        PinyinQueryResult Result,
        double Quality,
        double BaseScore);

    private sealed class Path
    {
        public static readonly Path Empty = new(new List<string>(), 0);

        public Path(List<string> segments, double score)
        {
            Segments = segments;
            Score = score;
        }

        public List<string> Segments { get; }

        public double Score { get; }

        public Path Append(string syllable, double score)
        {
            var segments = new List<string>(Segments.Count + 1);
            segments.AddRange(Segments);
            segments.Add(syllable);
            return new Path(segments, Score + score);
        }
    }
}
