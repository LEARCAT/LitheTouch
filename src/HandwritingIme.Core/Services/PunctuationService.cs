using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>中英标点自动切换 + 符号面板数据。</summary>
public static class PunctuationService
{
    private static readonly IReadOnlyDictionary<char, string> ChinesePunctuation = new Dictionary<char, string>
    {
        [','] = "，",
        ['.'] = "。",
        ['?'] = "？",
        ['!'] = "！",
        [':'] = "：",
        [';'] = "；",
        ['('] = "（",
        [')'] = "）",
        ['"'] = "“",
        ['\''] = "‘",
        ['<'] = "《",
        ['>'] = "》",
        ['['] = "【",
        [']'] = "】",
        ['\\'] = "、",
        ['/'] = "、",
        ['~'] = "～",
        ['@'] = "·",
    };

    public static readonly IReadOnlyList<string> ChineseSymbols = new[]
    {
        "，", "。", "、", "；", "：", "？", "！", "…", "—", "·", "“", "”", "‘", "’", "（", "）", "【", "】", "《", "》", "￥",
    };

    public static readonly IReadOnlyList<string> AsciiSymbols = new[]
    {
        "`", "~", "!", "@", "#", "$", "%", "^", "&", "*", "(", ")", "-", "_", "=", "+", "[", "]", "{", "}", "|", "\\", ";", ":", "'", "\"", ",", ".", "<", ">", "/", "?",
    };

    /// <summary>拼音 / 笔画模式下，空编码时把 ASCII 标点转成全角中文标点。</summary>
    public static string? ToChinese(char ascii)
        => ChinesePunctuation.TryGetValue(ascii, out var value) ? value : null;

    public static bool UsesChinesePunctuation(InputMode mode)
        => mode is InputMode.Pinyin or InputMode.Stroke;
}
