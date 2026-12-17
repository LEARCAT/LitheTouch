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
        AddUserWords(normalized, accumulator);

        if (accumulator.Count == 0)
        {
            return new PinyinQueryResult(
                normalized,
                paths.Count > 0 ? paths[0].Display : normalized,
                paths.Count > 0 ? paths[0].Segments : Array.Empty<SyllableSegment>(),
                Array.Empty<PinyinCandidate>(),
                "没有匹配的候选，按 Esc 清空编码");
        }

        var candidates = accumulator.Values
            .Select(item =>
            {
                var userCount = _userDictionary?.GetCount(item.Text) ?? 0;
                // 用户实际打过的词优先：原加成 4+log10(count)*8 太弱，用 100 次才 +20 分，
                // 敌不过新闻语料「中国」≈51 分的基础分，导致常用词总排在后面。
                // 提到 log10(count)*14、上限 42，让高频用户词能真正排到前面；
                // 单次使用只 +4，不会让偶尔打的词霸占首位。
                var userBoost = userCount > 0 ? 4 + Math.Min(38, Math.Log10(1 + userCount) * 14) : 0;
                var dailyBoost = DailyBoost.Value.GetValueOrDefault(item.Text);
                var score = item.Score + userBoost + dailyBoost;
                return new
                {
                    item.Text,
                    item.Frequency,
                    UserCount = userCount,
                    Score = score,
                };
            })
            .OrderByDescending(item => item.Score)
            .ThenByDescending(item => item.Frequency)
            .ThenBy(item => item.Text, StringComparer.Ordinal)
            .Take(maxCandidates)
            .ToArray();

        var min = double.MaxValue;
        var max = double.MinValue;
        foreach (var item in candidates)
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
        var result = candidates
            .Select(item => new PinyinCandidate(
                item.Text,
                Math.Round(0.35 + (0.65 * ((item.Score - min) / span)), 4),
                item.Frequency,
                item.UserCount))
            .ToArray();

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

        for (var index = 0; index < fullCount; index++)
        {
            var syllable = segmentation.Segments[index].Text;
            var variants = PinyinFuzzy.Variants(syllable, Fuzzy);
            var next = new Dictionary<int, int>();

            foreach (var (node, penalty) in nodes)
            {
                foreach (var variant in variants)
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

        foreach (var (node, penalty) in nodes)
        {
            if (partial is null)
            {
                Collect(node, pathBonus, penalty, directIsExact: true, accumulator);
                continue;
            }

            foreach (var variant in PinyinFuzzy.Variants(partial.Text, Fuzzy))
            {
                foreach (var child in _lexicon.Trie.Children(node))
                {
                    var syllableText = _lexicon.SyllableText(_lexicon.Trie.KeyOf(child));
                    if (!syllableText.StartsWith(variant, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var exact = syllableText.Length == partial.Text.Length;
                    Collect(child, pathBonus, penalty, exact, accumulator);
                }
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
            var score = Math.Log10(1 + word.Frequency) * 10;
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

    private void AddAbbreviation(string input, Dictionary<string, CandidateAccumulator> accumulator)
    {
        if (input.Contains('\''))
        {
            return;
        }

        var nodes = new List<(int Node, int FuzzyPenalty)> { (0, 0) };

        foreach (var character in input)
        {
            var variants = new List<char> { character };
            if (Fuzzy.NL)
            {
                if (character == 'n')
                {
                    variants.Add('l');
                }
                else if (character == 'l')
                {
                    variants.Add('n');
                }
            }

            var next = new Dictionary<int, int>();
            foreach (var (node, penalty) in nodes)
            {
                foreach (var variant in variants)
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
                // 简拼没有完整拼音信息，用“每个字的单字词频”补一点常见度信号。
                // 取平均而不是求和，避免十来个字的长机构名靠字数堆分。
                var characterBonus = word.Text.Length == 0
                    ? 0
                    : word.Text.Sum(character => Math.Log10(1 + _lexicon.CharacterFrequency(character)))
                        / word.Text.Length * 5.5;
                var score = (Math.Log10(1 + word.Frequency) * 10) - 25 + (direct ? 12 : 0)
                    + characterBonus - (penalty * 1.5);

                if (!direct)
                {
                    // 简拼同样优先短词：zg 不应先出“中国人民解放军”。
                    score -= 1.1 * Math.Min(8, Math.Max(0, word.Text.Length - 1));
                }

                AddCandidate(accumulator, word.Text, word.Frequency, score);
            });
        }
    }

    private void AddUserWords(string input, Dictionary<string, CandidateAccumulator> accumulator)
    {
        if (_userDictionary is null)
        {
            return;
        }

        // 输入里的撇号去掉一次即可，不要在每个用户词条里重复计算。
        var compactInput = input.Replace("'", string.Empty, StringComparison.Ordinal);
        foreach (var pair in _userDictionary.Snapshot())
        {
            var word = pair.Key;
            var pinyin = pair.Value.Pinyin;
            if (string.IsNullOrWhiteSpace(pinyin))
            {
                continue;
            }

            var syllables = pinyin.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (syllables.Length == 0)
            {
                continue;
            }

            var plain = string.Concat(syllables).ToLowerInvariant();
            var initials = string.Concat(syllables.Select(syllable => char.ToLowerInvariant(syllable[0])));
            var matchFull = plain.StartsWith(compactInput, StringComparison.Ordinal);
            var matchAbbreviation = initials.StartsWith(compactInput, StringComparison.Ordinal);
            if (!matchFull && !matchAbbreviation)
            {
                continue;
            }

            var existing = _lexicon.WordId(word);
            var frequency = existing >= 0 ? _lexicon.Word(existing).Frequency : 1;
            var exact = plain.Length == compactInput.Length || initials.Length == compactInput.Length;
            var score = (Math.Log10(1 + frequency) * 10) + (exact ? 25 : 0) + (matchAbbreviation ? 0 : 4);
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
