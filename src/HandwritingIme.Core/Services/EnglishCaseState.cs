using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 英文大小写状态机。按「当前正在输入的单词」记录：
///   * 首字母是否大写（Shift 单个字母的临时大写）；
///   * 是否所有字母都大写（用户逐字大写）；
///   * CapsLock 是否开启；
///   * 是否处于句首（上次提交以 . ! ? 结尾）。
/// 输出候选时统一套用同一套规则，避免用户改字/退格后状态错乱。
/// </summary>
public sealed class EnglishCaseState
{
    private bool _hasLetters;
    private bool _firstLetterUpper;
    private bool _allLettersUpper = true;
    private int _letterCount;

    public EnglishCaseState(bool sentenceCapitalization = true)
    {
        SentenceCapitalization = sentenceCapitalization;
    }

    /// <summary>句首自动大写开关。</summary>
    public bool SentenceCapitalization { get; }

    /// <summary>CapsLock 状态，由键盘钩子注入。</summary>
    public bool CapsLock { get; set; }

    /// <summary>下一个单词是否处于句首。</summary>
    public bool SentenceStart { get; private set; } = true;

    public bool HasLetters => _hasLetters;

    /// <summary>当前候选/单词应使用的大小写形态。</summary>
    public EnglishCaseMode Mode
    {
        get
        {
            if (CapsLock)
            {
                return EnglishCaseMode.Upper;
            }

            if (_hasLetters)
            {
                // 单个 Shift 大写按首字母大写处理；至少两个大写字母才视为全大写输入。
                if (_allLettersUpper && _letterCount >= 2)
                {
                    return EnglishCaseMode.Upper;
                }

                if (_firstLetterUpper || (SentenceCapitalization && SentenceStart))
                {
                    return EnglishCaseMode.Capitalized;
                }

                return EnglishCaseMode.Lower;
            }

            return SentenceCapitalization && SentenceStart
                ? EnglishCaseMode.Capitalized
                : EnglishCaseMode.Lower;
        }
    }

    /// <summary>开始/重置当前单词（清空编码时调用，不改句首状态）。</summary>
    public void ResetWord()
    {
        _hasLetters = false;
        _firstLetterUpper = false;
        _allLettersUpper = true;
        _letterCount = 0;
    }

    /// <summary>新会话：回到句首。</summary>
    public void ResetSession()
    {
        ResetWord();
        SentenceStart = true;
    }

    /// <summary>记录用户输入的一个字母是否大写（Shift XOR CapsLock）。</summary>
    public void AppendLetter(bool isUpper)
    {
        if (!_hasLetters)
        {
            _hasLetters = true;
            _firstLetterUpper = isUpper;
        }

        _letterCount++;
        _allLettersUpper &= isUpper;
    }

    /// <summary>把词库中的小写候选转换成当前大小写形态。</summary>
    public string Apply(string? word)
    {
        if (string.IsNullOrEmpty(word))
        {
            return string.Empty;
        }

        return Mode switch
        {
            EnglishCaseMode.Upper => word.ToUpperInvariant(),
            EnglishCaseMode.Capitalized => char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant(),
            _ => word.ToLowerInvariant(),
        };
    }

    /// <summary>
    /// 直接上屏用户键入的文本：保留用户输入的大小写，只在句首把第一个小写字母提升为大写。
    /// </summary>
    public string ApplyToTyped(string? text)
    {
        if (string.IsNullOrEmpty(text)
            || CapsLock
            || !SentenceCapitalization
            || !SentenceStart)
        {
            return text ?? string.Empty;
        }

        for (var index = 0; index < text.Length; index++)
        {
            if (!char.IsLetter(text[index]))
            {
                continue;
            }

            if (!char.IsLower(text[index]))
            {
                return text;
            }

            var chars = text.ToCharArray();
            chars[index] = char.ToUpperInvariant(chars[index]);
            return new string(chars);
        }

        return text;
    }

    /// <summary>提交一段文本后更新句首状态，并清空当前单词标记。</summary>
    public void NotifyCommitted(string? committedText)
    {
        ResetWord();

        var trimmed = committedText?.TrimEnd();
        if (string.IsNullOrEmpty(trimmed))
        {
            return;
        }

        var last = trimmed[^1];
        if (EnglishPunctuation.IsSentenceTerminator(last))
        {
            SentenceStart = true;
        }
        else if (char.IsLetterOrDigit(last) || last is ')' or ']' or '}' or '%' or '\'' or '"')
        {
            SentenceStart = false;
        }
        else if (last is '(' or '[' or '{' or '-' or '/' or '@' or '#' or '&' or '*')
        {
            // 句首的左括号/引号后仍然按句首处理。
            SentenceStart = true;
        }
        else
        {
            // 逗号、分号、冒号、右引号等：仍在句子中间。
            SentenceStart = false;
        }
    }

    public override string ToString() => $"{Mode} (sentenceStart={SentenceStart}, caps={CapsLock})";
}
