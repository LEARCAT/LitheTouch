namespace HandwritingIme.Core.Services;

/// <summary>
/// 英文词频词库：加载随程序集嵌入的 <c>Data/english/frequency.txt.gz</c>，
/// 构建字符 Trie，支持按前缀取回高频单词。纯 C#，可在 Linux 上单测。
/// </summary>
public sealed class EnglishLexicon
{
    /// <summary>与生成脚本、UserEnglishDictionary 保持一致的最大词长。</summary>
    public const int MaxWordLength = 24;

    private static readonly Lazy<EnglishLexicon> Default =
        new(LoadEmbedded, LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly List<LexiconWord> _words;
    private readonly Dictionary<string, int> _wordIds;
    private readonly TokenTrie _trie;

    private EnglishLexicon(List<LexiconWord> words, Dictionary<string, int> wordIds, TokenTrie trie)
    {
        _words = words;
        _wordIds = wordIds;
        _trie = trie;
    }

    public static EnglishLexicon Instance => Default.Value;

    public int WordCount => _words.Count;

    public int TrieNodeCount => _trie.NodeCount;

    /// <summary>从内嵌数据加载（生产路径）。</summary>
    public static EnglishLexicon LoadEmbedded()
    {
        using var reader = InputData.OpenText("english/frequency.txt.gz");
        return Load(reader);
    }

    /// <summary>从文本加载。每行：小写单词\t正整数词频。</summary>
    public static EnglishLexicon Load(TextReader reader)
    {
        NmCompat.ThrowIfNull(reader);

        // 先按词去重并保留最大词频，再建 Trie，避免重复边。
        var frequencies = new Dictionary<string, int>(StringComparer.Ordinal);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var tab = line.IndexOf('\t');
            if (tab <= 0 || !int.TryParse(line[(tab + 1)..], out var frequency) || frequency < 1)
            {
                continue;
            }

            var word = line[..tab].Trim().ToLowerInvariant();
            if (!IsValidWord(word))
            {
                continue;
            }

            if (!frequencies.TryGetValue(word, out var existing) || frequency > existing)
            {
                frequencies[word] = frequency;
            }
        }

        var words = new List<LexiconWord>(frequencies.Count);
        var wordIds = new Dictionary<string, int>(frequencies.Count, StringComparer.Ordinal);
        var trie = new TokenTrie();
        foreach (var pair in frequencies)
        {
            var id = words.Count;
            var word = new LexiconWord(id, pair.Key, pair.Value);
            words.Add(word);
            wordIds[pair.Key] = id;
            trie.Add(Keys(pair.Key), id, pair.Value);
        }

        return new EnglishLexicon(words, wordIds, trie);
    }

    /// <summary>按前缀取回最多 limit 个候选，词频降序、同频按字典序。</summary>
    public IReadOnlyList<LexiconWord> Search(string? prefix, int limit = 8)
    {
        limit = NmCompat.Clamp(limit, 0, 1000);
        if (limit == 0 || !TryNormalizePrefix(prefix, out var normalized))
        {
            return Array.Empty<LexiconWord>();
        }

        var node = _trie.Root;
        foreach (var character in normalized)
        {
            var child = _trie.FindChild(node, Key(character));
            if (child < 0)
            {
                return Array.Empty<LexiconWord>();
            }

            node = child;
        }

        var matches = new List<LexiconWord>();
        _trie.Collect(node, Math.Min(1000, limit * 4), (wordId, _) => matches.Add(_words[wordId]));
        return matches
            .OrderByDescending(word => word.Frequency)
            .ThenBy(word => word.Text, StringComparer.Ordinal)
            .Take(limit)
            .ToArray();
    }

    public LexiconWord? Lookup(string? word)
    {
        if (string.IsNullOrWhiteSpace(word))
        {
            return null;
        }

        var normalized = word.Trim().ToLowerInvariant();
        return _wordIds.TryGetValue(normalized, out var id) ? _words[id] : null;
    }

    public bool Contains(string? word) => Lookup(word) is not null;

    public int Frequency(string? word) => Lookup(word)?.Frequency ?? 0;

    /// <summary>词库只接受小写字母、撇号与连字符，长度 1..24。</summary>
    public static bool IsValidWord(string? word)
    {
        if (string.IsNullOrEmpty(word) || word.Length > MaxWordLength)
        {
            return false;
        }

        if (word[0] is < 'a' or > 'z')
        {
            return false;
        }

        foreach (var character in word)
        {
            if (character is not (>= 'a' and <= 'z' or '\'' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    public static bool TryNormalizePrefix(string? input, out string prefix)
    {
        prefix = string.Empty;
        if (input is null)
        {
            return false;
        }

        var normalized = input.Trim().ToLowerInvariant();
        if (normalized.Length == 0 || normalized.Length > MaxWordLength)
        {
            return false;
        }

        foreach (var character in normalized)
        {
            if (character is not (>= 'a' and <= 'z' or '\'' or '-'))
            {
                return false;
            }
        }

        prefix = normalized;
        return true;
    }

    internal static int Key(char character) => character switch
    {
        >= 'a' and <= 'z' => character - 'a',
        '\'' => 26,
        '-' => 27,
        _ => -1,
    };

    private static int[] Keys(string word)
    {
        var keys = new int[word.Length];
        for (var index = 0; index < word.Length; index++)
        {
            keys[index] = Key(word[index]);
        }

        return keys;
    }
}
