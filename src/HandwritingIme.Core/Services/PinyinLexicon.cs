using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>词库中的一个词及其词频。</summary>
public sealed record LexiconWord(int Id, string Text, int Frequency);

/// <summary>
/// 拼音词库：加载派生数据，构建「音节 Trie」与「首字母（简拼）Trie」。
/// 纯 C#，不依赖 Win32，可在 Linux 上直接单测。
/// </summary>
public sealed class PinyinLexicon
{
    private static readonly Lazy<PinyinLexicon> Default = new(LoadEmbedded, LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly List<LexiconWord> _words;
    private readonly Dictionary<string, int> _wordIds;
    private readonly Dictionary<string, int> _syllableIds;
    private readonly string[] _syllableTexts;
    private readonly TokenTrie _trie;
    private readonly TokenTrie _abbreviationTrie;
    private readonly Dictionary<char, int> _characterFrequencies;
    private readonly IReadOnlyDictionary<string, long> _syllableFrequencies;

    private PinyinLexicon(
        List<LexiconWord> words,
        Dictionary<string, int> wordIds,
        Dictionary<string, int> syllableIds,
        List<string> syllableTexts,
        TokenTrie trie,
        TokenTrie abbreviationTrie,
        IReadOnlyDictionary<string, long> syllableFrequencies)
    {
        _words = words;
        _wordIds = wordIds;
        _syllableIds = syllableIds;
        _syllableTexts = syllableTexts.ToArray();
        _trie = trie;
        _abbreviationTrie = abbreviationTrie;
        _syllableFrequencies = syllableFrequencies;
        Syllabifier = new PinyinSyllabifier(syllableFrequencies);

        // 单字词频，用于简拼候选的“字面常见度”加成（例如 nh → 你好）。
        _characterFrequencies = new Dictionary<char, int>();
        foreach (var word in words)
        {
            if (word.Text.Length == 1)
            {
                var character = word.Text[0];
                _characterFrequencies[character] = Math.Max(
                    _characterFrequencies.GetValueOrDefault(character),
                    word.Frequency);
            }
        }
    }

    public static PinyinLexicon Instance => Default.Value;

    public int WordCount => _words.Count;

    public int TrieNodeCount => _trie.NodeCount + _abbreviationTrie.NodeCount;

    public PinyinSyllabifier Syllabifier { get; }

    /// <summary>所有合法音节及其频次（T9 键盘把音节映射成数字串时需要）。</summary>
    public IReadOnlyDictionary<string, long> SyllableFrequencies => _syllableFrequencies;

    internal TokenTrie Trie => _trie;

    internal TokenTrie AbbreviationTrie => _abbreviationTrie;

    internal LexiconWord Word(int id) => _words[id];

    internal int CharacterFrequency(char character)
        => _characterFrequencies.GetValueOrDefault(character);

    internal int FindSyllable(string syllable) => _syllableIds.TryGetValue(syllable, out var id) ? id : -1;

    internal string SyllableText(int id) => _syllableTexts[id];

    internal int AbbreviationKey(char initial)
    {
        var value = char.ToLowerInvariant(initial) - 'a';
        return value is >= 0 and < 26 ? value : -1;
    }

    /// <summary>从内嵌数据加载（生产路径）。</summary>
    public static PinyinLexicon LoadEmbedded()
    {
        using var lexicon = InputData.OpenText("pinyin/lexicon.txt.gz");
        using var syllables = InputData.OpenText("pinyin/syllables.txt");
        using var chars = InputData.OpenText("pinyin/chars.txt");
        return Load(lexicon, syllables, chars);
    }

    /// <summary>
    /// 从文本加载。lexicon 每行：词\t词频\t音节（空格分隔）；syllables 每行：音节\t频次；
    /// chars 每行：汉字\t读音1,读音2。
    /// </summary>
    public static PinyinLexicon Load(TextReader lexicon, TextReader syllables, TextReader chars)
    {
        NmCompat.ThrowIfNull(lexicon);
        NmCompat.ThrowIfNull(syllables);
        NmCompat.ThrowIfNull(chars);

        var syllableFrequencies = new Dictionary<string, long>(StringComparer.Ordinal);
        string? line;
        while ((line = syllables.ReadLine()) is not null)
        {
            var parts = line.Split('\t');
            if (parts.Length < 2 || parts[0].Length == 0 || !long.TryParse(parts[1], out var frequency))
            {
                continue;
            }

            syllableFrequencies[parts[0]] = Math.Max(1, frequency);
        }

        var syllableIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var syllableTexts = new List<string>();
        foreach (var pair in syllableFrequencies.OrderByDescending(pair => pair.Value))
        {
            syllableIds[pair.Key] = syllableTexts.Count;
            syllableTexts.Add(pair.Key);
        }

        var words = new List<LexiconWord>();
        var wordIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var variants = new HashSet<(string Word, string Pinyin)>();
        var trie = new TokenTrie();
        var abbreviationTrie = new TokenTrie();

        while ((line = lexicon.ReadLine()) is not null)
        {
            var parts = line.Split('\t');
            if (parts.Length < 3 || parts[0].Length == 0 || !int.TryParse(parts[1], out var frequency))
            {
                continue;
            }

            var word = parts[0];
            var syllablesOfWord = parts[2].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (syllablesOfWord.Length == 0)
            {
                continue;
            }

            if (!variants.Add((word, parts[2])))
            {
                continue;
            }

            var wordId = GetOrAddWord(words, wordIds, word, Math.Max(1, frequency));
            if (TryBuildKeys(syllablesOfWord, syllableIds, out var keys, out var abbreviationKeys))
            {
                trie.Add(keys, wordId, words[wordId].Frequency);
                abbreviationTrie.Add(abbreviationKeys, wordId, words[wordId].Frequency);
            }
        }

        // 单字兜底：补上 pinyin-data 里有读音、但 jieba 词表未覆盖的字。
        while ((line = chars.ReadLine()) is not null)
        {
            var parts = line.Split('\t');
            if (parts.Length < 2 || parts[0].Length != 1)
            {
                continue;
            }

            var character = parts[0];
            foreach (var reading in parts[1].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!syllableIds.ContainsKey(reading) || !variants.Add((character, reading)))
                {
                    continue;
                }

                var wordId = GetOrAddWord(words, wordIds, character, 1);
                var keys = new[] { syllableIds[reading] };
                var abbreviation = reading[0] - 'a';
                if (abbreviation is < 0 or >= 26)
                {
                    continue;
                }

                trie.Add(keys, wordId, words[wordId].Frequency);
                abbreviationTrie.Add(new[] { abbreviation }, wordId, words[wordId].Frequency);
            }
        }

        return new PinyinLexicon(words, wordIds, syllableIds, syllableTexts, trie, abbreviationTrie, syllableFrequencies);
    }

    internal int WordId(string text) => _wordIds.TryGetValue(text, out var id) ? id : -1;

    private static int GetOrAddWord(
        List<LexiconWord> words,
        Dictionary<string, int> wordIds,
        string text,
        int frequency)
    {
        if (wordIds.TryGetValue(text, out var existing))
        {
            var word = words[existing];
            if (frequency > word.Frequency)
            {
                words[existing] = word with { Frequency = frequency };
            }

            return existing;
        }

        var id = words.Count;
        words.Add(new LexiconWord(id, text, frequency));
        wordIds[text] = id;
        return id;
    }

    private static bool TryBuildKeys(
        IReadOnlyList<string> syllables,
        IReadOnlyDictionary<string, int> syllableIds,
        out int[] keys,
        out int[] abbreviationKeys)
    {
        keys = new int[syllables.Count];
        abbreviationKeys = new int[syllables.Count];

        for (var index = 0; index < syllables.Count; index++)
        {
            var syllable = syllables[index];
            if (!syllableIds.TryGetValue(syllable, out var id))
            {
                keys = Array.Empty<int>();
                abbreviationKeys = Array.Empty<int>();
                return false;
            }

            keys[index] = id;
            var initial = syllable[0];
            var abbreviation = initial - 'a';
            if (abbreviation is < 0 or >= 26)
            {
                keys = Array.Empty<int>();
                abbreviationKeys = Array.Empty<int>();
                return false;
            }

            abbreviationKeys[index] = abbreviation;
        }

        return true;
    }
}
