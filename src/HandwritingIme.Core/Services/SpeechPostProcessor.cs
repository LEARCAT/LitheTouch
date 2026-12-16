using System.Text;
using System.Text.RegularExpressions;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 语音结果后处理选项。默认值面向中文听写。
/// </summary>
public sealed record SpeechPostProcessOptions
{
    /// <summary>把中文语境里的 ASCII 标点整理为全角中文标点，并合并重复标点。</summary>
    public bool NormalizePunctuation { get; init; } = true;

    /// <summary>去掉相邻的重复词（例如「我们 我们」）。</summary>
    public bool RemoveDuplicateWords { get; init; } = true;

    /// <summary>全角字母/数字/空格转半角。</summary>
    public bool NormalizeFullWidth { get; init; } = true;

    /// <summary>在中文与英文单词之间补一个空格（数字与中文之间不补）。</summary>
    public bool SpaceAroundLatin { get; init; } = true;

    /// <summary>最终结果没有句末标点时按中文习惯补「。」（仅含中文的文本）。</summary>
    public bool AppendTerminalPunctuation { get; init; } = true;
}

/// <summary>
/// 平台无关的语音结果整理：标点、重复词、数字/英文夹带、中文习惯标点、首尾空格。
/// 纯函数，不依赖 Win32 / 音频设备，可直接在 Linux 上单测。
/// </summary>
public static partial class SpeechPostProcessor
{
    private static readonly Dictionary<char, char> AsciiToChinesePunctuation = new()
    {
        [','] = '，',
        ['.'] = '。',
        ['?'] = '？',
        ['!'] = '！',
        [':'] = '：',
        [';'] = '；',
        ['('] = '（',
        [')'] = '）',
    };

    private static readonly HashSet<char> TerminalPunctuation = new() { '。', '！', '？', '…', '!', '?', '.' };

    private static readonly HashSet<char> ClausePunctuation = new() { '，', '、', '；', '：', ',', ';', ':' };

    private static readonly HashSet<char> ClosingQuotes = new() { '”', '’', '）', '》', '】', '」', '』', '"', '\'' };

    private static readonly HashSet<char> LeadingNoise = new() { '，', ',', '。', '.', '、', '；', ';', '：', ':' };

    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    private static readonly Regex SpaceBeforePunctuationRegex =
        new(@"\s+([，。！？；：、,.!?;:%％])", RegexOptions.Compiled);

    private static readonly Regex SpaceBetweenChineseRegex =
        new(@"(?<=[\u4e00-\u9fff])\s+(?=[\u4e00-\u9fff])", RegexOptions.Compiled);

    private static readonly Regex SpaceBeforeClosingChineseRegex =
        new(@"\s+(?=[，。！？；：、”’）》】])", RegexOptions.Compiled);

    private static readonly Regex SpaceAfterOpeningChineseRegex =
        new(@"(?<=[“‘（《【])\s+", RegexOptions.Compiled);

    private static readonly Regex SpaceBetweenChineseAndDigitRegex =
        new(@"(?<=[\u4e00-\u9fff])\s+(?=\d)|(?<=\d)\s+(?=[\u4e00-\u9fff])", RegexOptions.Compiled);

    private static readonly Regex SpaceAfterChineseBeforeLatinRegex =
        new(@"(?<=[\u4e00-\u9fff])(?=[A-Za-z])", RegexOptions.Compiled);

    private static readonly Regex SpaceBeforeChineseAfterLatinRegex =
        new(@"(?<=[A-Za-z])(?=[\u4e00-\u9fff])", RegexOptions.Compiled);

    private static readonly Regex RepeatedPunctuationRegex =
        new(@"([，,。.！!？?；;：:])\1+", RegexOptions.Compiled);

    private static readonly Regex EllipsisRegex = new(@"\.{3,}", RegexOptions.Compiled);

    private static readonly Regex CjkRegex = new(@"[\u4e00-\u9fff]", RegexOptions.Compiled);

    /// <summary>
    /// 整理一段识别文本。<paramref name="isFinal"/> 为 false（部分结果）时不补句末标点，
    /// 避免实时文字反复跳动。
    /// </summary>
    public static string Process(string? text, bool isFinal, SpeechPostProcessOptions? options = null)
    {
        var opt = options ?? new SpeechPostProcessOptions();

        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var value = text;

        if (opt.NormalizeFullWidth)
        {
            value = NormalizeFullWidth(value);
        }

        value = WhitespaceRegex.Replace(value, " ").Trim();

        if (opt.RemoveDuplicateWords)
        {
            value = RemoveDuplicateWords(value);
        }

        var containsChinese = CjkRegex.IsMatch(value);

        if (opt.NormalizePunctuation && containsChinese)
        {
            value = NormalizePunctuation(value);
        }

        value = SpaceBeforePunctuationRegex.Replace(value, "$1");
        value = SpaceBeforeClosingChineseRegex.Replace(value, string.Empty);
        value = SpaceBetweenChineseRegex.Replace(value, string.Empty);
        value = SpaceBetweenChineseAndDigitRegex.Replace(value, string.Empty);
        value = SpaceAfterOpeningChineseRegex.Replace(value, string.Empty);

        if (opt.SpaceAroundLatin)
        {
            value = SpaceAfterChineseBeforeLatinRegex.Replace(value, " ");
            value = SpaceBeforeChineseAfterLatinRegex.Replace(value, " ");
        }

        value = WhitespaceRegex.Replace(value, " ").Trim();

        if (containsChinese)
        {
            value = StripLeadingPunctuation(value);
        }

        if (isFinal && opt.AppendTerminalPunctuation)
        {
            value = EnsureTerminalPunctuation(value, containsChinese);
        }

        return value.Trim();
    }

    private static string NormalizeFullWidth(string value)
    {
        var builder = new StringBuilder(value.Length);

        foreach (var character in value)
        {
            if (character == '\u3000')
            {
                builder.Append(' ');
            }
            else if (character is >= '\uFF01' and <= '\uFF5E')
            {
                builder.Append((char)(character - 0xFEE0));
            }
            else
            {
                builder.Append(character);
            }
        }

        return builder.ToString();
    }

    private static string RemoveDuplicateWords(string value)
    {
        var tokens = value.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 2)
        {
            return value;
        }

        var kept = new List<string>(tokens.Length);
        foreach (var token in tokens)
        {
            // 只合并长度 >= 2 的词，避免把「看 看」「哈 哈」这类有意重复压成一个字。
            if (kept.Count > 0
                && token.Length >= 2
                && string.Equals(kept[^1], token, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            kept.Add(token);
        }

        return NmCompat.Join(' ', kept);
    }

    private static string NormalizePunctuation(string value)
    {
        value = EllipsisRegex.Replace(value, "……");

        var builder = new StringBuilder(value.Length);
        var openingDoubleQuote = true;
        var openingSingleQuote = true;

        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];

            if (character == '"')
            {
                builder.Append(openingDoubleQuote ? '“' : '”');
                openingDoubleQuote = !openingDoubleQuote;
                continue;
            }

            if (character == '\'')
            {
                var previous = FindPreviousNonSpace(value, index);
                var next = FindNextNonSpace(value, index);
                if (IsAsciiWord(previous) && IsAsciiWord(next))
                {
                    // 英文缩写 / 所有格的撇号保持原样（don't、it's）。
                    builder.Append(character);
                }
                else
                {
                    builder.Append(openingSingleQuote ? '‘' : '’');
                    openingSingleQuote = !openingSingleQuote;
                }

                continue;
            }

            if (!AsciiToChinesePunctuation.TryGetValue(character, out var chinese))
            {
                builder.Append(character);
                continue;
            }

            var prev = FindPreviousNonSpace(value, index);
            var following = FindNextNonSpace(value, index);

            // 小数点、版本号、英文缩写中的标点不转换（3.14、v1.2、e.g）。
            if (character == '.' && char.IsDigit(prev) && char.IsDigit(following))
            {
                builder.Append(character);
                continue;
            }

            if (character is ',' or '.' or ':' or ';' && IsAsciiWord(prev) && IsAsciiWord(following))
            {
                builder.Append(character);
                continue;
            }

            builder.Append(chinese);
        }

        var normalized = builder.ToString();

        // 「。。」「！！！」「，，」等重复标点只保留一个；「……」是合法省略号，不在匹配集合里。
        return RepeatedPunctuationRegex.Replace(normalized, "$1");
    }

    private static string StripLeadingPunctuation(string value)
    {
        var index = 0;
        while (index < value.Length && (char.IsWhiteSpace(value[index]) || LeadingNoise.Contains(value[index])))
        {
            index++;
        }

        return index == 0 ? value : value[index..];
    }

    private static string EnsureTerminalPunctuation(string value, bool containsChinese)
    {
        if (value.Length == 0 || !containsChinese)
        {
            // 纯英文结果保持原样，避免出现「hello。」这种混搭。
            return value;
        }

        var index = value.Length - 1;
        while (index >= 0 && ClosingQuotes.Contains(value[index]))
        {
            index--;
        }

        if (index < 0)
        {
            return value;
        }

        var last = value[index];
        if (TerminalPunctuation.Contains(last))
        {
            return value;
        }

        if (ClausePunctuation.Contains(last))
        {
            return NmCompat.Concat(value.Substring(0, index), "。", value.Substring(index + 1));
        }

        return value + "。";
    }

    private static char FindPreviousNonSpace(string value, int index)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            if (!char.IsWhiteSpace(value[i]))
            {
                return value[i];
            }
        }

        return '\0';
    }

    private static char FindNextNonSpace(string value, int index)
    {
        for (var i = index + 1; i < value.Length; i++)
        {
            if (!char.IsWhiteSpace(value[i]))
            {
                return value[i];
            }
        }

        return '\0';
    }

    private static bool IsAsciiWord(char character)
        => character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9';
}
