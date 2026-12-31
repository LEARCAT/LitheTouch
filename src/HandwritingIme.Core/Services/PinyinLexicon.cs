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
        // 对数只按「词频值 / 字频值」各算一次：字频用字符下标数组，词频按出现过的频次缓存，
        // 数值公式与原逐词逐字 Math.Log10 完全一致。
        var characterLogs = new double[char.MaxValue + 1];
        foreach (var pair in _characterFrequencies)
        {
            characterLogs[pair.Key] = Math.Log10(1 + pair.Value);
        }

        var scoreCache = new Dictionary<int, double>();
        for (var index = 0; index < words.Count; index++)
        {
            var word = words[index];
            if (!scoreCache.TryGetValue(word.Frequency, out var baseScore))
            {
                baseScore = Math.Log10(1 + word.Frequency) * 10;
                scoreCache[word.Frequency] = baseScore;
            }

            _baseScores[index] = baseScore;
            if (word.Text.Length == 0)
            {
                continue;
            }

            var sum = 0d;
            foreach (var character in word.Text)
            {
                sum += characterLogs[character];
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
        var syllableTexts = new List<string>(syllableFrequencies.Count);
        foreach (var pair in syllableFrequencies.OrderByDescending(pair => pair.Value))
        {
            syllableIds[pair.Key] = syllableTexts.Count;
            syllableTexts.Add(pair.Key);
        }
        var syllableTable = new SyllableLookup(syllableTexts);

        // 词库逐行只读一次：先保留原始行，第二遍再按偏移解析。
        // 原实现为 40 万行每行创建 ParsedRow + 多个数组/子串，这里改为第二遍直接扫描行内区间，
        // 且音节用按首字母分桶的无分配查找定位，结果与逐行 Split 完全一致。
        var rows = new List<string>();
        // 单字数量上限是 char 全集：直接用字符下标数组，省去逐字字典查找。
        var primaryIds = new int[char.MaxValue + 1];
        var bestFreq = new int[char.MaxValue + 1];
        for (var index = 0; index < primaryIds.Length; index++)
        {
            primaryIds[index] = -1;
        }
        while ((line = lexicon.ReadLine()) is not null)
        {
            rows.Add(line);

            // 单字行形如「字<TAB>词频<TAB>音节…」：前两列之间只有一个字符。
            if (line.Length < 3 || line[0] == '\t' || line[1] != '\t')
            {
                continue;
            }

            var tab2 = line.IndexOf('\t', 2);
            if (tab2 < 2 || !TryParseInt(line, 2, tab2 - 2, out var frequency))
            {
                continue;
            }

            var syllableEnd = line.IndexOf('\t', tab2 + 1);
            if (syllableEnd < 0)
            {
                syllableEnd = line.Length;
            }

            var tokenStart = tab2 + 1;
            while (tokenStart < syllableEnd && line[tokenStart] == ' ')
            {
                tokenStart++;
            }

            if (tokenStart >= syllableEnd)
            {
                continue;
            }

            var tokenEnd = tokenStart;
            while (tokenEnd < syllableEnd && line[tokenEnd] != ' ')
            {
                tokenEnd++;
            }

            syllableTable.TryFind(line, tokenStart, tokenEnd - tokenStart, out var primaryId);
            var character = line[0];
            if (frequency > bestFreq[character])
            {
                bestFreq[character] = frequency;
                primaryIds[character] = primaryId;
            }
        }

        var words = new List<LexiconWord>(rows.Count);
        var wordIds = new Dictionary<string, int>(rows.Count, StringComparer.Ordinal);
        // (word, pinyin) 去重直接比较原始行内的两段区间：重复词条不再分配字符串，
        // 只有通过去重的唯一词条才创建 word 字符串。单字条目另记一份小集合给字表兜底复用。
        var seenRanges = new RangeDedupe(rows, rows.Count);
        var singleVariants = new HashSet<(string Word, string Pinyin)>();
        var trie = new TokenTrie();
        var abbreviationTrie = new TokenTrie();
        var syllableIdBuffer = new int[8];
        var abbreviationBuffer = new int[8];
        var primaryBuffer = new int[8];

        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            var tab1 = row.IndexOf('\t');
            if (tab1 <= 0)
            {
                continue;
            }

            var tab2 = row.IndexOf('\t', tab1 + 1);
            if (tab2 < 0 || !TryParseInt(row, tab1 + 1, tab2 - tab1 - 1, out var rawFrequency))
            {
                continue;
            }

            var pinyinStart = tab2 + 1;
            var pinyinEnd = row.IndexOf('\t', pinyinStart);
            if (pinyinEnd < 0)
            {
                pinyinEnd = row.Length;
            }

            var required = Math.Max(8, tab1);
            if (syllableIdBuffer.Length < required)
            {
                var size = Math.Max(required, syllableIdBuffer.Length * 2);
                syllableIdBuffer = new int[size];
                abbreviationBuffer = new int[size];
                primaryBuffer = new int[size];
            }

            var syllableCount = 0;
            var position = pinyinStart;
            while (position < pinyinEnd)
            {
                while (position < pinyinEnd && row[position] == ' ')
                {
                    position++;
                }

                if (position >= pinyinEnd)
                {
                    break;
                }

                var start = position;
                while (position < pinyinEnd && row[position] != ' ')
                {
                    position++;
                }

                if (syllableCount == syllableIdBuffer.Length)
                {
                    var size = syllableIdBuffer.Length * 2;
                    Array.Resize(ref syllableIdBuffer, size);
                    Array.Resize(ref abbreviationBuffer, size);
                    Array.Resize(ref primaryBuffer, size);
                }

                syllableTable.TryFind(row, start, position - start, out var syllableId);
                syllableIdBuffer[syllableCount] = syllableId;
                abbreviationBuffer[syllableCount] = syllableId >= 0 ? syllableTable.Initial(syllableId) : -1;
                syllableCount++;
            }

            if (syllableCount == 0)
            {
                continue;
            }

            if (!seenRanges.TryAdd(row, tab1, pinyinStart, pinyinEnd, rowIndex))
            {
                continue;
            }

            var word = row.Substring(0, tab1);
            if (word.Length == 1)
            {
                singleVariants.Add((word, row.Substring(pinyinStart, pinyinEnd - pinyinStart)));
            }

            var wordId = GetOrAddWord(words, wordIds, word, Math.Max(1, rawFrequency));
            var wordFrequency = words[wordId].Frequency;
            var keysValid = true;
            for (var index = 0; index < syllableCount; index++)
            {
                if (syllableIdBuffer[index] < 0 || abbreviationBuffer[index] < 0)
                {
                    keysValid = false;
                    break;
                }
            }

            if (keysValid)
            {
                trie.Add(new ReadOnlySpan<int>(syllableIdBuffer, 0, syllableCount), wordId, wordFrequency);
                abbreviationTrie.Add(new ReadOnlySpan<int>(abbreviationBuffer, 0, syllableCount), wordId, wordFrequency);
            }

            // 额外注册「逐字最高频读音」：修正词库里多音字异读导致的查不到。
            // 只在与原标注不同、且每个字都有读音时才加，避免污染简拼 Trie。
            if (word.Length > 1)
            {
                var allFound = true;
                for (var index = 0; index < word.Length; index++)
                {
                    var primaryId = primaryIds[word[index]];
                    if (primaryId < 0)
                    {
                        allFound = false;
                        break;
                    }

                    primaryBuffer[index] = primaryId;
                }

                var sameAsOriginal = allFound && word.Length == syllableCount;
                if (sameAsOriginal)
                {
                    for (var index = 0; index < word.Length; index++)
                    {
                        if (primaryBuffer[index] != syllableIdBuffer[index])
                        {
                            sameAsOriginal = false;
                            break;
                        }
                    }
                }

                if (allFound && !sameAsOriginal)
                {
                    var primaryValid = true;
                    for (var index = 0; index < word.Length; index++)
                    {
                        if (syllableTable.Initial(primaryBuffer[index]) < 0)
                        {
                            primaryValid = false;
                            break;
                        }
                    }

                    if (primaryValid)
                    {
                        // 常用读音索引的权重略低，保持词库原标注优先，避免改变已有正确候选的顺序。
                        trie.Add(new ReadOnlySpan<int>(primaryBuffer, 0, word.Length), wordId, Math.Max(1, wordFrequency / 2));
                    }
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
                if (!syllableIds.ContainsKey(reading) || !singleVariants.Add((character, reading)))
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

    /// <summary>无分配读取整数：纯数字走手算，其余格式回退到 int.TryParse 保持原有语义。</summary>
    private static bool TryParseInt(string text, int start, int length, out int value)
    {
        if (length <= 0)
        {
            value = 0;
            return false;
        }

        if (length <= 9)
        {
            var digits = true;
            for (var index = 0; index < length; index++)
            {
                if (text[start + index] is < '0' or > '9')
                {
                    digits = false;
                    break;
                }
            }

            if (digits)
            {
                var result = 0;
                for (var index = 0; index < length; index++)
                {
                    result = (result * 10) + (text[start + index] - '0');
                }

                value = result;
                return true;
            }
        }

        return int.TryParse(text.Substring(start, length), out value);
    }

    /// <summary>几百条音节的只读索引：按字符串哈希定位，支持直接查行内区间，避免逐音节分配子串。</summary>
    private sealed class SyllableLookup
    {
        private readonly string[] _texts;
        private readonly Dictionary<int, int[]> _hashBuckets;
        private readonly int[] _initials;

        public SyllableLookup(List<string> texts)
        {
            _texts = texts.ToArray();
            _initials = new int[_texts.Length];
            var buckets = new Dictionary<int, List<int>>();
            for (var id = 0; id < _texts.Length; id++)
            {
                var text = _texts[id];
                var initial = text.Length > 0 ? text[0] - 'a' : -1;
                _initials[id] = initial is >= 0 and < 26 ? initial : -1;
                var hash = Hash(text, 0, text.Length);
                if (!buckets.TryGetValue(hash, out var list))
                {
                    list = new List<int>(1);
                    buckets[hash] = list;
                }

                list.Add(id);
            }

            _hashBuckets = new Dictionary<int, int[]>(buckets.Count);
            foreach (var pair in buckets)
            {
                _hashBuckets[pair.Key] = pair.Value.ToArray();
            }
        }

        public int Initial(int id) => _initials[id];

        public bool TryFind(string source, int start, int length, out int id)
        {
            if (length <= 0 || start < 0 || length > source.Length - start)
            {
                id = -1;
                return false;
            }

            var hash = Hash(source, start, length);
            if (_hashBuckets.TryGetValue(hash, out var bucket))
            {
                for (var index = 0; index < bucket.Length; index++)
                {
                    var candidate = bucket[index];
                    var text = _texts[candidate];
                    if (text.Length == length && string.CompareOrdinal(text, 0, source, start, length) == 0)
                    {
                        id = candidate;
                        return true;
                    }
                }
            }

            id = -1;
            return false;
        }

        private static int Hash(string text, int start, int length)
        {
            unchecked
            {
                var hash = (int)2166136261u;
                for (var index = 0; index < length; index++)
                {
                    hash = (hash ^ text[start + index]) * 16777619;
                }

                return hash ^ (length * 31);
            }
        }
    }

    /// <summary>
    /// 词条 (word, pinyin) 去重表：键直接是原始行里的两段字符区间，按哈希分桶后比对字符内容；
    /// 不创建字符串、不调用 string.GetHashCode，重复行直接丢弃。
    /// </summary>
    private sealed class RangeDedupe
    {
        private struct Entry
        {
            public int RowIndex;
            public int WordLength;
            public int PinyinStart;
            public int PinyinEnd;
        }

        private readonly List<string> _rows;
        private readonly int[] _buckets;
        private int[] _next;
        private Entry[] _entries;
        private int _count;

        public RangeDedupe(List<string> rows, int expected)
        {
            _rows = rows;
            var bucketCount = 16;
            while (bucketCount < expected)
            {
                bucketCount <<= 1;
            }

            _buckets = new int[bucketCount];
            for (var index = 0; index < _buckets.Length; index++)
            {
                _buckets[index] = -1;
            }

            var capacity = Math.Max(16, expected);
            _entries = new Entry[capacity];
            _next = new int[capacity];
        }

        public bool TryAdd(string row, int wordLength, int pinyinStart, int pinyinEnd, int rowIndex)
        {
            var hash = Hash(row, wordLength, pinyinStart, pinyinEnd);
            var bucket = hash & (_buckets.Length - 1);
            var pinyinLength = pinyinEnd - pinyinStart;
            for (var entry = _buckets[bucket]; entry >= 0; entry = _next[entry])
            {
                var existing = _entries[entry];
                if (existing.WordLength != wordLength || existing.PinyinEnd - existing.PinyinStart != pinyinLength)
                {
                    continue;
                }

                var otherRow = _rows[existing.RowIndex];
                if (string.CompareOrdinal(row, 0, otherRow, 0, wordLength) == 0
                    && string.CompareOrdinal(row, pinyinStart, otherRow, existing.PinyinStart, pinyinLength) == 0)
                {
                    return false;
                }
            }

            if (_count == _entries.Length)
            {
                Array.Resize(ref _entries, _entries.Length * 2);
                Array.Resize(ref _next, _next.Length * 2);
            }

            var index = _count++;
            _entries[index] = new Entry
            {
                RowIndex = rowIndex,
                WordLength = wordLength,
                PinyinStart = pinyinStart,
                PinyinEnd = pinyinEnd,
            };
            _next[index] = _buckets[bucket];
            _buckets[bucket] = index;
            return true;
        }

        private static int Hash(string row, int wordLength, int pinyinStart, int pinyinEnd)
        {
            unchecked
            {
                var hash = (int)2166136261u;
                for (var index = 0; index < wordLength; index++)
                {
                    hash = (hash ^ row[index]) * 16777619;
                }

                hash = (hash ^ 0xFFFF) * 16777619;
                for (var index = pinyinStart; index < pinyinEnd; index++)
                {
                    hash = (hash ^ row[index]) * 16777619;
                }

                return hash;
            }
        }
    }
}
