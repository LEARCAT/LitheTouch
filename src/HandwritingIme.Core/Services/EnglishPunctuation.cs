namespace HandwritingIme.Core.Services;

/// <summary>英文标点与空格规则：哪些标点后自动补空格、哪些字符可以留在单词内部。</summary>
public static class EnglishPunctuation
{
    /// <summary>单词内部字符：字母、撇号（don't）、连字符（well-known）。</summary>
    public static bool IsWordCharacter(char character)
        => char.IsLetter(character) || character is '\'' or '-';

    /// <summary>句末标点：提交后下一个单词回到句首大写状态。</summary>
    public static bool IsSentenceTerminator(char character)
        => character is '.' or '!' or '?' or '…';

    /// <summary>这些 ASCII 标点后自动补一个空格。</summary>
    public static bool AddsTrailingSpace(char character)
        => character is ',' or '.' or ';' or ':' or '?' or '!' or ')' or ']' or '}' or '%';

    /// <summary>给一段标点/符号补上规则要求的尾随空格。</summary>
    public static string Apply(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return AddsTrailingSpace(text[^1]) ? text + " " : text;
    }
}
