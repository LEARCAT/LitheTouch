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
    // 中文联想：首字 → 以该字开头的多字词（按词频降序）。上屏后按末字查词组。
    private readonly Dictionary<char, LexiconWord[]> _associationIndex;
    // 查询热路径的预计算分数：避免每个候选词每次按键都重算 Log10 / 逐字求和。
    private readonly double[] _baseScores;
    private readonly double[] _characterBonuses;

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

        // 单字词频（简拼候选的“字面常见度”加成）与联想索引单次遍历完成，
        // 避免 LINQ GroupBy / Count() / OrderBy 对数十万词条多次枚举与迭代器分配。
        _characterFrequencies = new Dictionary<char, int>();
        var associationGroups = new Dictionary<char, List<LexiconWord>>();
        foreach (var word in words)
        {
            if (word.Text.Length == 1)
            {
                var character = word.Text[0];
                _characterFrequencies[character] = Math.Max(
                    _characterFrequencies.GetValueOrDefault(character),
                    word.Frequency);
            }
            else
            {
                var first = word.Text[0];
                if (!associationGroups.TryGetValue(first, out var list))
                {
                    list = new List<LexiconWord>();
                    associationGroups.Add(first, list);
                }

                list.Add(word);
            }
        }

        // 联想索引：按首字分组、组内按词频降序（同频按文字 Ordinal 升序）。
        _associationIndex = new Dictionary<char, LexiconWord[]>(associationGroups.Count);
        foreach (var group in associationGroups)
        {
            var list = group.Value;
            list.Sort(static (a, b) =>
            {
                var cmp = b.Frequency.CompareTo(a.Frequency);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.Text, b.Text);
            });
            _associationIndex[group.Key] = list.ToArray();
        }

        _baseScores = new double[words.Count];
        _characterBonuses = new double[words.Count];
        for (var index = 0; index < words.Count; index++)
        {
            var word = words[index];
            _baseScores[index] = Math.Log10(1 + word.Frequency) * 10;
            if (word.Text.Length == 0)
            {
                continue;
            }

            var sum = 0d;
            foreach (var character in word.Text)
            {
                sum += Math.Log10(1 + _characterFrequencies.GetValueOrDefault(character));
            }

            _characterBonuses[index] = sum / word.Text.Length * 5.5;
        }
    }

    /// <summary>
    /// 中文联想：取以 <paramref name="firstChar"/> 开头的多字词，按词频降序返回前
    /// <paramref name="maxCount"/> 个。用于上屏一个字后给出可续接的词组候选。
    /// </summary>
    public IReadOnlyList<string> QueryAssociations(char firstChar, int maxCount)
    {
        if (maxCount <= 0 || !_associationIndex.TryGetValue(firstChar, out var words))
        {
            return Array.Empty<string>();
        }

        return words.Take(maxCount).Select(word => word.Text).ToArray();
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

    internal double BaseScore(int wordId) => _baseScores[wordId];

    internal double CharacterBonus(int wordId) => _characterBonuses[wordId];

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

        // 先读入并解析全部词条（40 万行，一次性驻留内存，加载完即可释放局部变量）。
        // 之所以分两遍：词库里部分词组的多音字标的是冷僻异读（如「手机」= shou wei、
        // 「但是」= tan ti），按正确拼音查不到。单字条目的词频反映常用读音，
        // 第一遍统计「字 → 最高频读音」，第二遍给词组额外注册一套正确读音索引。
        // 解析结果只做一次 Split，第二遍直接复用，省去 40 万次重复切分与分配。
        var parsed = new List<ParsedRow>();
        while ((line = lexicon.ReadLine()) is not null)
        {
            var parts = line.Split('\t');
            if (parts.Length < 3 || parts[0].Length == 0 || !int.TryParse(parts[1], out var frequency))
            {
                continue;
            }

            var rowSyllables = parts[2].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (rowSyllables.Length == 0)
            {
                continue;
            }

            parsed.Add(new ParsedRow(parts[0], frequency, parts[2], rowSyllables));
        }

        var primaryReading = new Dictionary<char, string>();
        var bestFreq = new Dictionary<char, int>();
        foreach (var row in parsed)
        {
            if (row.Word.Length != 1 || row.RawFrequency <= bestFreq.GetValueOrDefault(row.Word[0]))
            {
                continue;
            }

            bestFreq[row.Word[0]] = row.RawFrequency;
            primaryReading[row.Word[0]] = row.Syllables[0];
        }

        var words = new List<LexiconWord>();
        var wordIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var variants = new HashSet<(string Word, string Pinyin)>();
        var trie = new TokenTrie();
        var abbreviationTrie = new TokenTrie();

        foreach (var row in parsed)
        {
            var word = row.Word;
            var syllablesOfWord = row.Syllables;
            if (!variants.Add((word, row.Pinyin)))
            {
                continue;
            }

            var wordId = GetOrAddWord(words, wordIds, word, Math.Max(1, row.RawFrequency));
            if (TryBuildKeys(syllablesOfWord, syllableIds, out var keys, out var abbreviationKeys))
            {
                trie.Add(keys, wordId, words[wordId].Frequency);
                abbreviationTrie.Add(abbreviationKeys, wordId, words[wordId].Frequency);
            }

            // 额外注册「逐字最高频读音」：修正词库里多音字异读导致的查不到。
            // 只在与原标注不同、且每个字都有读音时才加，避免污染简拼 Trie。
            if (word.Length > 1)
            {
                var common = new string[word.Length];
                var allFound = true;
                for (var i = 0; i < word.Length; i++)
                {
                    if (!primaryReading.TryGetValue(word[i], out var reading) || !syllableIds.ContainsKey(reading))
                    {
                        allFound = false;
                        break;
                    }
                    common[i] = reading;
                }

                var sameAsOriginal = allFound && common.Length == syllablesOfWord.Length;
                if (sameAsOriginal)
                {
                    for (var i = 0; i < common.Length; i++)
                    {
                        if (!string.Equals(common[i], syllablesOfWord[i], StringComparison.Ordinal))
                        {
                            sameAsOriginal = false;
                            break;
                        }
                    }
                }

                if (allFound && !sameAsOriginal
                    && TryBuildKeys(common, syllableIds, out var commonKeys, out _))
                {
                    // 常用读音索引的权重略低，保持词库原标注优先，避免改变已有正确候选的顺序。
                    trie.Add(commonKeys, wordId, Math.Max(1, words[wordId].Frequency / 2));
                }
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

    private readonly struct ParsedRow
    {
        public ParsedRow(string word, int rawFrequency, string pinyin, string[] syllables)
        {
            Word = word;
            RawFrequency = rawFrequency;
            Pinyin = pinyin;
            Syllables = syllables;
        }

        public string Word { get; }

        public int RawFrequency { get; }

        public string Pinyin { get; }

        public string[] Syllables { get; }
    }
}
