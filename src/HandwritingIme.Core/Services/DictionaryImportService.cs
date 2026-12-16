using System.Text;
using System.Text.RegularExpressions;

namespace HandwritingIme.Core.Services;

/// <summary>一次词库导入的结果。</summary>
public sealed record DictionaryImportResult(
    string Format,
    int Imported,
    int Skipped,
    IReadOnlyList<string> MessageLines)
{
    public bool HasEntries => Imported > 0;
}

/// <summary>
/// 主流输入法词库导入：把外部词库解析为「词 + 拼音」并写入用户词库。
/// 支持搜狗细胞词库 .scel、通用文本 / CSV、Rime 的 .dict.yaml，
/// 以及本项目自身的 JSON 备份。纯逻辑，不依赖 Win32，便于单测。
/// </summary>
public static class DictionaryImportService
{
    private static readonly Regex PinyinLine = new(
        @"^\s*(?<word>[\p{L}\p{N}_-]+)\s+[\t,;]?\s*(?<pinyin>[a-z']+(?:\s+[a-z']+)*)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex RimeEntry = new(
        @"^\s*-\s+name:\s*(?<word>[^\s]+).*?\bcode:\s*(?<code>[a-z0-9\s]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>按扩展名与文件头自动识别格式并导入；失败时返回结果中的错误说明，不抛出。</summary>
    public static DictionaryImportResult Import(string path, UserPinyinDictionary target)
    {
        NmCompat.ThrowIfNull(target);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return Failure("文件不存在", $"找不到词库文件：{path}");
        }

        try
        {
            var bytes = File.ReadAllBytes(path);
            var extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
            var format = DetectFormat(bytes, extension);
            var entries = format switch
            {
                "搜狗细胞词库 (.scel)" => ParseSogouScel(bytes),
                "Rime 词库 (.yaml)" => ParseRimeYaml(bytes),
                "JSON 词库" => ParseJson(bytes),
                _ => ParseText(bytes),
            };

            var imported = 0;
            var skipped = 0;
            foreach (var (word, pinyin) in entries)
            {
                if (string.IsNullOrWhiteSpace(word) || string.IsNullOrWhiteSpace(pinyin) || !LooksLikeChineseWord(word))
                {
                    skipped++;
                    continue;
                }

                // 保留既有学习词频：词库导入以 1 次记录，不覆盖用户已上屏的高频词。
                if (target.GetCount(word) <= 0)
                {
                    target.AddWord(word, NormalizePinyin(pinyin), 1);
                }

                imported++;
            }

            if (!target.Save() && target.LastError is not null)
            {
                return new DictionaryImportResult(format, imported, skipped, new[] { $"词条已解析，但保存失败：{target.LastError}" });
            }

            var message = new List<string>
            {
                imported > 0
                    ? $"已从 {System.IO.Path.GetFileName(path)} 导入 {imported} 条词条（跳过 {skipped} 条）。"
                    : "没有解析到可用词条，请确认文件是该输入法的词库格式。",
            };
            return new DictionaryImportResult(format, imported, skipped, message);
        }
        catch (Exception ex)
        {
            return Failure("未知", $"导入失败：{ex.Message}");
        }
    }

    /// <summary>供 UI 展示的支持格式说明。</summary>
    public const string SupportedFormats =
        "支持搜狗细胞词库 (*.scel)、通用文本词库 (*.txt / *.csv：每行「词 拼音」)、" +
        "Rime 词库 (*.dict.yaml) 与本项目 JSON 备份。";

    private static DictionaryImportResult Failure(string format, string message)
        => new(format, 0, 0, new[] { message });

    private static string DetectFormat(byte[] bytes, string extension)
    {
        if (extension is ".scel" || HasHeader(bytes, new byte[] { 0x40, 0x15, 0x00, 0x00, 0x44, 0x43, 0x53 }))
        {
            return "搜狗细胞词库 (.scel)";
        }

        var probe = Decode(bytes, 128);
        var trimmed = probe.TrimStart();
        if (trimmed.StartsWith("{") || trimmed.StartsWith("["))
        {
            return "JSON 词库";
        }

        if (extension is ".yaml" or ".yml" || trimmed.Contains("pinyin:", StringComparison.OrdinalIgnoreCase))
        {
            return "Rime 词库 (.yaml)";
        }

        return "文本词库";
    }

    private static bool HasHeader(byte[] data, byte[] header)
    {
        if (data.Length < header.Length)
        {
            return false;
        }

        for (var index = 0; index < header.Length; index++)
        {
            if (data[index] != header[index])
            {
                return false;
            }
        }

        return true;
    }

    private static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        return Encoding.UTF8.GetString(bytes);
    }

    private static string Decode(byte[] bytes, int maxChars)
    {
        var text = Decode(bytes);
        return text.Length <= maxChars ? text : text[..maxChars];
    }

    private static bool LooksLikeChineseWord(string word)
        => word.Length is >= 1 and <= 32 && word.All(ch => ch is >= '\u3400' and <= '\u9FFF');

    private static string NormalizePinyin(string pinyin)
        => NmCompat.Join(' ', pinyin
            .Replace('’', '\'')
            .ToLowerInvariant()
            .Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(part => part.All(ch => ch is >= 'a' and <= 'z' or '\''))
            .Take(16));

    private static IEnumerable<(string Word, string Pinyin)> ParseText(byte[] bytes)
    {
        var text = Decode(bytes);
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#"))
            {
                continue;
            }

            var match = PinyinLine.Match(line);
            if (match.Success)
            {
                yield return (match.Groups["word"].Value.Trim(), match.Groups["pinyin"].Value.Trim());
                continue;
            }

            // 兼容「拼音 词」顺序以及带词频的 CSV（词,拼音,频次）。
            var parts = line.Split(new[] { '\t', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Trim().Trim('"'))
                .Where(part => part.Length > 0)
                .ToArray();
            if (parts.Length < 2)
            {
                continue;
            }

            if (IsPinyinText(parts[0]) && !IsPinyinText(parts[1]))
            {
                yield return (parts[1], parts[0]);
            }
            else if (!IsPinyinText(parts[0]) && IsPinyinText(parts[1]))
            {
                yield return (parts[0], parts[1]);
            }
        }
    }

    private static bool IsPinyinText(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        return value.All(ch => ch is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or '\'' or ' ');
    }

    private static IEnumerable<(string Word, string Pinyin)> ParseRimeYaml(byte[] bytes)
    {
        var text = Decode(bytes);
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var match = RimeEntry.Match(line);
            if (match.Success)
            {
                yield return (match.Groups["word"].Value.Trim(), match.Groups["code"].Value.Trim());
                continue;
            }

            // 常见 Rime 文本：词\tpinyin\t频次 或 「词 拼音」。
            var parts = line.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && !line.TrimStart().StartsWith("-"))
            {
                yield return (parts[0], parts[1]);
            }
        }
    }

    private static IEnumerable<(string Word, string Pinyin)> ParseJson(byte[] bytes)
    {
        using var document = System.Text.Json.JsonDocument.Parse(bytes);
        if (document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
            && document.RootElement.TryGetProperty("words", out var words)
            && words.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            foreach (var pair in words.EnumerateObject())
            {
                var pinyin = pair.Value.TryGetProperty("pinyin", out var property) ? property.GetString() : null;
                if (!string.IsNullOrEmpty(pinyin))
                {
                    yield return (pair.Name, pinyin);
                }
            }

            yield break;
        }

        foreach (var element in document.RootElement.EnumerateArray())
        {
            var word = element.TryGetProperty("word", out var w) ? w.GetString()
                : element.TryGetProperty("text", out var t) ? t.GetString() : null;
            var pinyin = element.TryGetProperty("pinyin", out var p) ? p.GetString() : null;
            if (!string.IsNullOrEmpty(word) && !string.IsNullOrEmpty(pinyin))
            {
                yield return (word, pinyin);
            }
        }
    }

    /// <summary>
    /// 解析搜狗细胞词库：拼音表位于 0x1540，词组表从 0x2628 开始，均为 UTF-16LE。
    /// 词组记录 = 同音词数(2) + 拼音索引表长度(2) + 索引表 + N×(词长(2)+词+扩展长(2)+扩展)。
    /// </summary>
    private static IEnumerable<(string Word, string Pinyin)> ParseSogouScel(byte[] data)
    {
        const int pinyinTableStart = 0x1540;
        const int wordTableStart = 0x2628;
        if (data.Length <= wordTableStart || !HasHeader(data, new byte[] { 0x40, 0x15, 0x00, 0x00 }))
        {
            yield break;
        }

        var pinyinTable = new Dictionary<int, string>();
        var cursor = pinyinTableStart + 4; // 跳过 9D 01 00 00 标记
        while (cursor + 4 <= wordTableStart)
        {
            var index = BitConverter.ToUInt16(data, cursor);
            var length = BitConverter.ToUInt16(data, cursor + 2);
            cursor += 4;
            if (length == 0 || cursor + length > wordTableStart)
            {
                break;
            }

            var pinyin = Encoding.Unicode.GetString(data, cursor, length).Replace(' ', '\0').Trim('\0');
            pinyinTable[index] = pinyin;
            cursor += length;
        }

        cursor = wordTableStart;
        while (cursor + 4 <= data.Length)
        {
            var homophones = BitConverter.ToUInt16(data, cursor);
            var pinyinBytes = BitConverter.ToUInt16(data, cursor + 2);
            cursor += 4;
            if (pinyinBytes == 0 || cursor + pinyinBytes > data.Length || homophones == 0)
            {
                break;
            }

            var syllables = new List<string>();
            for (var offset = 0; offset + 1 < pinyinBytes; offset += 2)
            {
                var key = BitConverter.ToUInt16(data, cursor + offset);
                if (pinyinTable.TryGetValue(key, out var syllable))
                {
                    syllables.Add(syllable);
                }
            }

            cursor += pinyinBytes;
            var pinyinText = NmCompat.Join(' ', syllables);
            for (var index = 0; index < homophones; index++)
            {
                if (cursor + 2 > data.Length)
                {
                    yield break;
                }

                var wordLength = BitConverter.ToUInt16(data, cursor);
                cursor += 2;
                if (wordLength == 0 || cursor + wordLength > data.Length)
                {
                    yield break;
                }

                var word = Encoding.Unicode.GetString(data, cursor, wordLength).Trim('\0');
                cursor += wordLength;
                if (cursor + 2 > data.Length)
                {
                    yield break;
                }

                var extensionLength = BitConverter.ToUInt16(data, cursor);
                cursor += 2;
                cursor += extensionLength; // 前 2 字节为词频，其余保留；不覆盖用户学习词频
                if (cursor > data.Length)
                {
                    yield break;
                }

                yield return (word, pinyinText);
            }
        }
    }
}
