using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 英文输入引擎：前缀补全（词频 + 用户词频）→ 无结果时编辑距离 1 拼写纠正。
/// 输出统一为小写词形，大小写由 <see cref="EnglishCaseState"/> 决定。
/// </summary>
public sealed class EnglishEngine
{
    private const int LexiconSearchLimit = 240;
    private const int MaxCandidates = 20;

    private readonly EnglishLexicon _lexicon;
    private readonly UserEnglishDictionary? _userDictionary;
    private readonly EnglishSpellChecker _spellChecker;

    public EnglishEngine(EnglishLexicon lexicon, UserEnglishDictionary? userDictionary = null)
    {
        _lexicon = lexicon ?? throw new ArgumentNullException(nameof(lexicon));
        _userDictionary = userDictionary;
        _spellChecker = new EnglishSpellChecker(_lexicon);
    }

    public EnglishQueryResult Query(string? input, EnglishInputOptions? options = null, int maxCandidates = 8)
    {
        options = (options ?? EnglishInputOptions.Default).Normalized();
        maxCandidates = NmCompat.Clamp(maxCandidates, 1, MaxCandidates);

        if (string.IsNullOrWhiteSpace(input))
        {
            return EnglishQueryResult.Empty(string.Empty, "输入英文，例如 hel → hello");
        }

        if (!EnglishLexicon.TryNormalizePrefix(input, out var prefix))
        {
            return EnglishQueryResult.Empty(input.Trim(), "英文只支持字母、撇号与连字符");
        }

        if (!options.CompletionEnabled)
        {
            return EnglishQueryResult.Empty(prefix, "英文补全已关闭，空格/回车直接上屏");
        }

        var accumulator = new Dictionary<string, CandidateAccumulator>(StringComparer.Ordinal);
        foreach (var word in _lexicon.Search(prefix, LexiconSearchLimit))
        {
            // 完全匹配优先：输入 a / don 时先给 a / don，再给更长的高频词。
            Add(accumulator, word.Text, word.Frequency, exact: string.Equals(word.Text, prefix, StringComparison.Ordinal));
        }

        AddUserWords(prefix, accumulator);

        if (accumulator.Count > 0)
        {
            var candidates = BuildCandidates(accumulator, maxCandidates);
            return new EnglishQueryResult(prefix, candidates, string.Empty, EnglishCandidateKind.Completion);
        }

        if (options.AutoCorrect)
        {
            var corrections = _spellChecker.Suggest(prefix, maxCandidates);
            if (corrections.Count > 0)
            {
                var map = new Dictionary<string, CandidateAccumulator>(StringComparer.Ordinal);
                foreach (var word in corrections)
                {
                    Add(map, word.Text, word.Frequency);
                }

                var candidates = BuildCandidates(map, maxCandidates);
                return new EnglishQueryResult(
                    prefix,
                    candidates,
                    "没有补全，已给出拼写建议",
                    EnglishCandidateKind.Correction);
            }
        }

        return EnglishQueryResult.Empty(prefix, "没有匹配的单词，空格/回车直接上屏");
    }

    private void AddUserWords(string prefix, Dictionary<string, CandidateAccumulator> accumulator)
    {
        if (_userDictionary is null)
        {
            return;
        }

        foreach (var pair in _userDictionary.Snapshot())
        {
            if (!pair.Key.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var frequency = _lexicon.Lookup(pair.Key)?.Frequency ?? 10_000_000;
            Add(accumulator, pair.Key, frequency, pair.Value.Count);
        }
    }

    private void Add(
        Dictionary<string, CandidateAccumulator> accumulator,
        string text,
        int frequency,
        int? userCount = null,
        bool exact = false)
    {
        var count = userCount ?? _userDictionary?.GetCount(text) ?? 0;
        var score = (Math.Log10(1 + Math.Max(1, frequency)) * 10) + UserBoost(count);
        if (exact)
        {
            score += 20;
        }

        if (accumulator.TryGetValue(text, out var existing))
        {
            existing.Score = Math.Max(existing.Score, score);
            existing.Frequency = Math.Max(existing.Frequency, frequency);
            existing.UserCount = Math.Max(existing.UserCount, count);
            return;
        }

        accumulator[text] = new CandidateAccumulator(text, frequency, count, score);
    }

    /// <summary>用户实际输入过的词显著上浮；次数取对数，避免一次误点多词霸榜。</summary>
    private static double UserBoost(int count)
        => count <= 0 ? 0 : 12 + (Math.Log10(1 + count) * 8);

    private static IReadOnlyList<EnglishCandidate> BuildCandidates(
        Dictionary<string, CandidateAccumulator> accumulator,
        int maxCandidates)
    {
        var ordered = accumulator.Values
            .OrderByDescending(item => item.Score)
            .ThenByDescending(item => item.Frequency)
            .ThenBy(item => item.Text.Length)
            .ThenBy(item => item.Text, StringComparer.Ordinal)
            .Take(maxCandidates)
            .ToArray();

        var max = ordered.Max(item => item.Score);
        var min = ordered.Min(item => item.Score);
        var span = Math.Max(0.0001, max - min);

        return ordered
            .Select(item => new EnglishCandidate(
                item.Text,
                Math.Round(0.35 + (0.65 * ((item.Score - min) / span)), 4),
                item.Frequency,
                item.UserCount))
            .ToArray();
    }

    private sealed class CandidateAccumulator
    {
        public CandidateAccumulator(string text, int frequency, int userCount, double score)
        {
            Text = text;
            Frequency = frequency;
            UserCount = userCount;
            Score = score;
        }

        public string Text { get; }

        public int Frequency { get; set; }

        public int UserCount { get; set; }

        public double Score { get; set; }
    }
}
