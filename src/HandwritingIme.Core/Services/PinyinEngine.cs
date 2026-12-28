using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 拼音输入引擎：DP 音节切分 → 音节 Trie / 简拼 Trie 查询 → 词频 + 用户词频排序。
/// 支持全拼、简拼、前缀匹配、可配置模糊音；纯 C#，可在 Linux 单测。
/// </summary>
public sealed class PinyinEngine
{
    private const int MaxPathCandidates = 150;
    private const int MaxQueryCandidates = 400;

    // 日常聊天高频词加权表：jieba 新闻语料词频让「中国/人民」排最前，
    // 与日常输入差距大。这里给聊天常用词额外分数，加载一次全程共享。
    private static readonly Lazy<IReadOnlyDictionary<string, double>> DailyBoost = new(LoadDailyBoost,
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static IReadOnlyDictionary<string, double> LoadDailyBoost()
    {
        var map = new Dictionary<string, double>(StringComparer.Ordinal);
        try
        {
            using var reader = InputData.OpenText("pinyin/daily_boost.txt");
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }
                var parts = line.Split('\t');
                if (parts.Length >= 2 && double.TryParse(parts[1], out var boost))
                {
                    map[parts[0]] = boost;
                }
            }
        }
        catch (Exception)
        {
            // 加权表缺失不影响基本输入。
        }
        return map;
    }

    private readonly PinyinLexicon _lexicon;
    private readonly UserPinyinDictionary? _userDictionary;

    public PinyinEngine(
        PinyinLexicon lexicon,
        FuzzyPinyinOptions? fuzzy = null,
        UserPinyinDictionary? userDictionary = null)
    {
        _lexicon = lexicon ?? throw new ArgumentNullException(nameof(lexicon));
        Fuzzy = fuzzy?.Copy() ?? new FuzzyPinyinOptions();
        _userDictionary = userDictionary;
    }

    public FuzzyPinyinOptions Fuzzy { get; }

    public PinyinQueryResult Query(string? input, int maxCandidates = 120)
    {
        var normalized = PinyinSyllabifier.Normalize(input);
        maxCandidates = NmCompat.Clamp(maxCandidates, 1, MaxQueryCandidates);

        if (normalized.Length == 0)
        {
            return PinyinQueryResult.Empty(string.Empty, "输入拼音，例如 nihao、nh 或 nih");
        }

        var accumulator = new Dictionary<string, CandidateAccumulator>(StringComparer.Ordinal);
        var paths = _lexicon.Syllabifier.Segment(normalized, maxResults: 6);

        for (var index = 0; index < paths.Count; index++)
        {
            AddFullPath(paths[index], index, accumulator);
        }

        AddAbbreviation(normalized, accumulator);

        // 用户词快照与次数表只取一次：既供自造词匹配，也供候选排序加权，
        // 避免每个候选词都锁一次字典、以及每键两遍全量排序。
        IReadOnlyList<KeyValuePair<string, UserPinyinEntry>>? userSnapshot = _userDictionary?.Snapshot();
        Dictionary<string, int>? userCounts = null;
        if (userSnapshot is { Count: > 0 })
        {
            userCounts = new Dictionary<string, int>(userSnapshot.Count, StringComparer.Ordinal);
            for (var index = 0; index < userSnapshot.Count; index++)
            {
                var pair = userSnapshot[index];
                userCounts[pair.Key] = pair.Value.Count;
            }
        }

        AddUserWords(normalized, accumulator, userSnapshot);

        if (accumulator.Count == 0)
        {
            return new PinyinQueryResult(
                normalized,
                paths.Count > 0 ? paths[0].Display : normalized,
                paths.Count > 0 ? paths[0].Segments : Array.Empty<SyllableSegment>(),
                Array.Empty<PinyinCandidate>(),
                "没有匹配的候选，按 Esc 清空编码");
        }

        // LINQ Select + 三级 OrderBy 会为每个候选分配匿名对象与比较器；
        // 改为值类型数组 + List.Sort，排序条件与打分公式完全保持一致。
        var scored = new List<ScoredCandidate>(accumulator.Count);
        var boostMap = DailyBoost.Value;
        foreach (var item in accumulator.Values)
        {
            var userCount = userCounts is not null && userCounts.TryGetValue(item.Text, out var count) ? count : 0;
            // 用户实际打过的词优先：原加成 4+log10(count)*8 太弱，用 100 次才 +20 分，
            // 敌不过新闻语料「中国」≈51 分的基础分，导致常用词总排在后面。
            // 提到 log10(count)*14、上限 42，让高频用户词能真正排到前面；
            // 单次使用只 +4，不会让偶尔打的词霸占首位。
            var userBoost = userCount > 0 ? 4 + Math.Min(38, Math.Log10(1 + userCount) * 14) : 0;
            var dailyBoost = boostMap.GetValueOrDefault(item.Text);
            scored.Add(new ScoredCandidate(item.Text, item.Frequency, userCount, item.Score + userBoost + dailyBoost));
        }

        scored.Sort(static (left, right) =>
        {
            var cmp = right.Score.CompareTo(left.Score);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = right.Frequency.CompareTo(left.Frequency);
            return cmp != 0 ? cmp : string.CompareOrdinal(left.Text, right.Text);
        });

        var take = Math.Min(maxCandidates, scored.Count);
        var min = double.MaxValue;
        var max = double.MinValue;
        for (var index = 0; index < take; index++)
        {
            var score = scored[index].Score;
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
        var result = new PinyinCandidate[take];
        for (var index = 0; index < take; index++)
        {
            var item = scored[index];
            result[index] = new PinyinCandidate(
                item.Text,
                Math.Round(0.35 + (0.65 * ((item.Score - min) / span)), 4),
                item.Frequency,
                item.UserCount);
        }

        var best = paths.Count > 0 ? paths[0] : null;
        return new PinyinQueryResult(
            normalized,
            best?.Display ?? normalized,
            best?.Segments ?? Array.Empty<SyllableSegment>(),
            result,
            string.Empty);
    }

    public PinyinPage QueryPage(string? input, int pageIndex, int pageSize)
    {
        pageSize = NmCompat.Clamp(pageSize, 1, 20);
        var result = Query(input, MaxQueryCandidates);
        var items = CandidatePager.Slice(result.Candidates, pageIndex, pageSize, out var pageCount);
        var page = CandidatePager.ClampPage(pageIndex, pageCount);
        return new PinyinPage(items, page, pageCount, result.Candidates.Count, pageSize, result.CodeDisplay, result.Hint);
    }

    private void AddFullPath(
        SyllableSegmentation segmentation,
        int pathIndex,
        Dictionary<string, CandidateAccumulator> accumulator)
    {
        var pathBonus = Math.Max(0, 4 - pathIndex);
        var partial = segmentation.Segments.Count > 0 && segmentation.Segments[^1].IsPartial
            ? segmentation.Segments[^1]
            : null;
        var fullCount = partial is null ? segmentation.Segments.Count : segmentation.Segments.Count - 1;

        var nodes = new List<(int Node, int FuzzyPenalty)> { (0, 0) };
        var fuzzyEnabled = Fuzzy.AnyEnabled;

        for (var index = 0; index < fullCount; index++)
        {
            var syllable = segmentation.Segments[index].Text;
            var variants = fuzzyEnabled ? PinyinFuzzy.Variants(syllable, Fuzzy) : null;
            var next = new Dictionary<int, int>();

            foreach (var (node, penalty) in nodes)
            {
                if (!fuzzyEnabled)
                {
                    var syllableId = _lexicon.FindSyllable(syllable);
                    if (syllableId >= 0)
                    {
                        var child = _lexicon.Trie.FindChild(node, syllableId);
                        if (child >= 0 && (!next.TryGetValue(child, out var directCost) || penalty < directCost))
                        {
                            next[child] = penalty;
                        }
                    }

                    continue;
                }

                foreach (var variant in variants!)
                {
                    var syllableId = _lexicon.FindSyllable(variant);
                    if (syllableId < 0)
                    {
                        continue;
                    }

                    var child = _lexicon.Trie.FindChild(node, syllableId);
                    if (child < 0)
                    {
                        continue;
                    }

                    var cost = penalty + (variant == syllable ? 0 : 1);
                    if (!next.TryGetValue(child, out var existing) || cost < existing)
                    {
                        next[child] = cost;
                    }
                }
            }

            if (next.Count == 0)
            {
                return;
            }

            nodes = next
                .OrderBy(pair => pair.Value)
                .Take(16)
                .Select(pair => (pair.Key, pair.Value))
                .ToList();
        }

        var partialVariants = partial is not null && fuzzyEnabled
            ? PinyinFuzzy.Variants(partial.Text, Fuzzy)
            : null;
        foreach (var (node, penalty) in nodes)
        {
            if (partial is null)
            {
                Collect(node, pathBonus, penalty, directIsExact: true, accumulator);
                continue;
            }

            // 每个子节点只取一次并只 Collect 一次：多个模糊变体命中同一节点时，
            // 原实现会重复 Collect 但结果取最大值，语义完全相同。
            foreach (var child in _lexicon.Trie.Children(node))
            {
                var syllableText = _lexicon.SyllableText(_lexicon.Trie.KeyOf(child));
                var matched = partialVariants is null
                    ? syllableText.StartsWith(partial.Text, StringComparison.Ordinal)
                    : MatchesAnyVariant(syllableText, partialVariants);
                if (!matched)
                {
                    continue;
                }

                var exact = syllableText.Length == partial.Text.Length;
                Collect(child, pathBonus, penalty, exact, accumulator);
            }
        }
    }

    private void Collect(
        int node,
        int pathBonus,
        int fuzzyPenalty,
        bool directIsExact,
        Dictionary<string, CandidateAccumulator> accumulator)
    {
        _lexicon.Trie.Collect(node, MaxPathCandidates, (wordId, direct) =>
        {
            var word = _lexicon.Word(wordId);
            var exact = direct && directIsExact;
            var score = _lexicon.BaseScore(wordId);
            if (exact)
            {
                score += 30;
            }
            else
            {
                // 前缀输入时优先短词：nih 应把“你好”排在“你好吗”之前。
                score -= 1.1 * Math.Min(8, Math.Max(0, word.Text.Length - 1));
            }

            score += pathBonus - (fuzzyPenalty * 1.5);
            AddCandidate(accumulator, word.Text, word.Frequency, score);
        });
    }

    private static bool MatchesAnyVariant(string syllableText, IReadOnlyList<string> variants)
    {
        for (var index = 0; index < variants.Count; index++)
        {
            if (syllableText.StartsWith(variants[index], StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private void AddAbbreviation(string input, Dictionary<string, CandidateAccumulator> accumulator)
    {
        if (input.Contains('\''))
        {
            return;
        }

        var nodes = new List<(int Node, int FuzzyPenalty)> { (0, 0) };

        foreach (var character in input)
        {
            char[]? extra = null;
            if (Fuzzy.NL)
            {
                if (character == 'n')
                {
                    extra = new[] { 'l' };
                }
                else if (character == 'l')
                {
                    extra = new[] { 'n' };
                }
            }

            var next = new Dictionary<int, int>();
            foreach (var (node, penalty) in nodes)
            {
                var key0 = _lexicon.AbbreviationKey(character);
                if (key0 >= 0)
                {
                    var child0 = _lexicon.AbbreviationTrie.FindChild(node, key0);
                    if (child0 >= 0 && (!next.TryGetValue(child0, out var cost0) || penalty < cost0))
                    {
                        next[child0] = penalty;
                    }
                }

                if (extra is null)
                {
                    continue;
                }

                foreach (var variant in extra)
                {
                    var key = _lexicon.AbbreviationKey(variant);
                    if (key < 0)
                    {
                        continue;
                    }

                    var child = _lexicon.AbbreviationTrie.FindChild(node, key);
                    if (child < 0)
                    {
                        continue;
                    }

                    var cost = penalty + (variant == character ? 0 : 1);
                    if (!next.TryGetValue(child, out var existing) || cost < existing)
                    {
                        next[child] = cost;
                    }
                }
            }

            if (next.Count == 0)
            {
                return;
            }

            nodes = next.OrderBy(pair => pair.Value).Select(pair => (pair.Key, pair.Value)).ToList();
        }

        foreach (var (node, penalty) in nodes)
        {
            _lexicon.AbbreviationTrie.Collect(node, MaxPathCandidates, (wordId, direct) =>
            {
                var word = _lexicon.Word(wordId);
                // 单字词频加成与基础分在词库加载时已预计算，查询时直接取值。
                var score = _lexicon.BaseScore(wordId) - 25 + (direct ? 12 : 0)
                    + _lexicon.CharacterBonus(wordId) - (penalty * 1.5);

                if (!direct)
                {
                    // 简拼同样优先短词：zg 不应先出“中国人民解放军”。
                    score -= 1.1 * Math.Min(8, Math.Max(0, word.Text.Length - 1));
                }

                AddCandidate(accumulator, word.Text, word.Frequency, score);
            });
        }
    }

    private void AddUserWords(
        string input,
        Dictionary<string, CandidateAccumulator> accumulator,
        IReadOnlyList<KeyValuePair<string, UserPinyinEntry>>? snapshot)
    {
        if (snapshot is null || snapshot.Count == 0)
        {
            return;
        }

        // 输入里的撇号去掉一次即可，不要在每个用户词条里重复计算。
        var compactInput = input.Replace("'", string.Empty, StringComparison.Ordinal);
        System.Text.StringBuilder? plainBuilder = null;
        System.Text.StringBuilder? initialsBuilder = null;

        for (var index = 0; index < snapshot.Count; index++)
        {
            var pair = snapshot[index];
            var word = pair.Key;
            var pinyin = pair.Value.Pinyin;
            if (string.IsNullOrWhiteSpace(pinyin))
            {
                continue;
            }

            // 一次遍历同时算出全拼与首字母：替代 Split + Concat + LINQ Select 的多次分配。
            (plainBuilder ??= new System.Text.StringBuilder()).Clear();
            (initialsBuilder ??= new System.Text.StringBuilder()).Clear();
            var atSyllableStart = true;
            foreach (var raw in pinyin)
            {
                if (raw == ' ')
                {
                    atSyllableStart = true;
                    continue;
                }

                var lower = char.ToLowerInvariant(raw);
                plainBuilder.Append(lower);
                if (atSyllableStart)
                {
                    initialsBuilder.Append(lower);
                    atSyllableStart = false;
                }
            }

            if (plainBuilder.Length == 0)
            {
                continue;
            }

            var plain = plainBuilder.ToString();
            var initials = initialsBuilder.ToString();
            var matchFull = plain.StartsWith(compactInput, StringComparison.Ordinal);
            var matchAbbreviation = initials.StartsWith(compactInput, StringComparison.Ordinal);
            if (!matchFull && !matchAbbreviation)
            {
                continue;
            }

            var existing = _lexicon.WordId(word);
            var frequency = existing >= 0 ? _lexicon.Word(existing).Frequency : 1;
            var baseScore = existing >= 0 ? _lexicon.BaseScore(existing) : Math.Log10(1 + 1) * 10;
            var exact = plain.Length == compactInput.Length || initials.Length == compactInput.Length;
            var score = baseScore + (exact ? 25 : 0) + (matchAbbreviation ? 0 : 4);
            AddCandidate(accumulator, word, frequency, score);
        }
    }

    private static void AddCandidate(
        Dictionary<string, CandidateAccumulator> accumulator,
        string text,
        int frequency,
        double score)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (accumulator.TryGetValue(text, out var existing))
        {
            if (score > existing.Score)
            {
                existing.Score = score;
            }

            if (frequency > existing.Frequency)
            {
                existing.Frequency = frequency;
            }

            return;
        }

        accumulator[text] = new CandidateAccumulator(text, frequency, score);
    }

    private readonly struct ScoredCandidate
    {
        public ScoredCandidate(string text, int frequency, int userCount, double score)
        {
            Text = text;
            Frequency = frequency;
            UserCount = userCount;
            Score = score;
        }

        public string Text { get; }

        public int Frequency { get; }

        public int UserCount { get; }

        public double Score { get; }
    }

    private sealed class CandidateAccumulator
    {
        public CandidateAccumulator(string text, int frequency, double score)
        {
            Text = text;
            Frequency = frequency;
            Score = score;
        }

        public string Text { get; }

        public int Frequency { get; set; }

        public double Score { get; set; }
    }
}
