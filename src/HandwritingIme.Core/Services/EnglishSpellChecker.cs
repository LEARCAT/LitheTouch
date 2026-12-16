namespace HandwritingIme.Core.Services;

/// <summary>
/// 英文拼写纠正：生成编辑距离 1 的候选（删除、相邻交换、替换、插入），
/// 再用词库过滤并按词频排序。只在没有正常补全时由 <see cref="EnglishEngine"/> 调用。
/// </summary>
public sealed class EnglishSpellChecker
{
    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz";

    private readonly EnglishLexicon _lexicon;

    public EnglishSpellChecker(EnglishLexicon lexicon)
    {
        _lexicon = lexicon ?? throw new ArgumentNullException(nameof(lexicon));
    }

    public IReadOnlyList<LexiconWord> Suggest(string? word, int limit = 8)
    {
        limit = NmCompat.Clamp(limit, 1, 20);
        if (string.IsNullOrWhiteSpace(word))
        {
            return Array.Empty<LexiconWord>();
        }

        var input = word.Trim().ToLowerInvariant();
        if (input.Length is < 2 or > EnglishLexicon.MaxWordLength)
        {
            return Array.Empty<LexiconWord>();
        }

        foreach (var character in input)
        {
            if (character is not (>= 'a' and <= 'z' or '\'' or '-'))
            {
                return Array.Empty<LexiconWord>();
            }
        }

        var matches = new Dictionary<string, LexiconWord>(StringComparer.Ordinal);

        void Consider(string candidate)
        {
            if (!EnglishLexicon.IsValidWord(candidate) || matches.ContainsKey(candidate))
            {
                return;
            }

            if (_lexicon.Lookup(candidate) is { } entry)
            {
                matches[candidate] = entry;
            }
        }

        // 相邻字母交换：teh → the、recieve → receive。
        for (var index = 0; index < input.Length - 1; index++)
        {
            if (input[index] == input[index + 1])
            {
                continue;
            }

            var chars = input.ToCharArray();
            (chars[index], chars[index + 1]) = (chars[index + 1], chars[index]);
            Consider(new string(chars));
        }

        // 删除一个字母。
        for (var index = 0; index < input.Length; index++)
        {
            Consider(input.Remove(index, 1));
        }

        // 替换一个字母。
        for (var index = 0; index < input.Length; index++)
        {
            foreach (var letter in Alphabet)
            {
                if (letter == input[index])
                {
                    continue;
                }

                Consider(input[..index] + letter + input[(index + 1)..]);
            }
        }

        // 插入一个字母。
        for (var index = 0; index <= input.Length; index++)
        {
            foreach (var letter in Alphabet)
            {
                Consider(input[..index] + letter + input[index..]);
            }
        }

        return matches.Values
            .OrderByDescending(entry => entry.Frequency)
            .ThenBy(entry => Math.Abs(entry.Text.Length - input.Length))
            .ThenBy(entry => entry.Text, StringComparer.Ordinal)
            .Take(limit)
            .ToArray();
    }
}
