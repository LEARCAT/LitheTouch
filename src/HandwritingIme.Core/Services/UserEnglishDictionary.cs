using System.Text.Json;
using System.Text.Json.Serialization;

namespace HandwritingIme.Core.Services;

/// <summary>用户英文词条：输入次数与最近使用时间。</summary>
public sealed record UserEnglishEntry(
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("updatedAt")] DateTimeOffset UpdatedAt);

/// <summary>
/// 用户英文词频本地持久化（JSON）。与 <see cref="UserPinyinDictionary"/> 使用同一个
/// 配置目录，但写入独立文件（默认 %APPDATA%\HandwritingIme\user-english.json），
/// 路径由调用方注入，Core 不依赖 Win32，便于在 Linux 上单测。
/// </summary>
public sealed class UserEnglishDictionary
{
    private const int MaxCount = 1_000_000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, UserEnglishEntry> _entries = new(StringComparer.Ordinal);
    private readonly string? _path;

    public UserEnglishDictionary(string? path = null)
    {
        _path = path;
    }

    public string? Path => _path;

    public string? LastError { get; private set; }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>读取 JSON。文件不存在视为空词库；损坏时回退为空并记录 LastError。</summary>
    public bool Load()
    {
        lock (_gate)
        {
            _entries.Clear();
            LastError = null;

            if (string.IsNullOrWhiteSpace(_path) || !File.Exists(_path))
            {
                return true;
            }

            try
            {
                var json = File.ReadAllText(_path);
                var payload = JsonSerializer.Deserialize<Payload>(json, JsonOptions);
                if (payload?.Words is not null)
                {
                    foreach (var pair in payload.Words)
                    {
                        var word = Normalize(pair.Key);
                        if (word.Length > 0 && pair.Value is not null)
                        {
                            _entries[word] = pair.Value with { Count = NmCompat.Clamp(pair.Value.Count, 1, MaxCount) };
                        }
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                LastError = $"读取英文用户词库失败，已从空词库开始：{ex.Message}";
                _entries.Clear();
                return false;
            }
        }
    }

    /// <summary>原子写入 JSON。失败返回 false，不抛出。</summary>
    public bool Save()
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(_path))
            {
                return false;
            }

            try
            {
                var directory = System.IO.Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var json = JsonSerializer.Serialize(
                    new Payload { Version = 1, Words = new Dictionary<string, UserEnglishEntry>(_entries) },
                    JsonOptions);
                var temporary = _path + ".tmp";
                File.WriteAllText(temporary, json);
                NmCompat.MoveOverwrite(temporary, _path);
                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                LastError = $"写入英文用户词库失败：{ex.Message}";
                return false;
            }
        }
    }

    public int GetCount(string? word)
    {
        var normalized = Normalize(word);
        if (normalized.Length == 0)
        {
            return 0;
        }

        lock (_gate)
        {
            return _entries.TryGetValue(normalized, out var entry) ? entry.Count : 0;
        }
    }

    /// <summary>记录一次上屏；词条统一转小写，保证大小写不影响学习结果。</summary>
    public void RecordCommit(string? word, int delta = 1)
    {
        var normalized = Normalize(word);
        if (normalized.Length == 0 || delta <= 0)
        {
            return;
        }

        lock (_gate)
        {
            var count = delta;
            if (_entries.TryGetValue(normalized, out var entry))
            {
                count = Math.Min(MaxCount, entry.Count + delta);
            }

            _entries[normalized] = new UserEnglishEntry(count, DateTimeOffset.Now);
        }
    }

    public void AddWord(string word, int count = 1)
    {
        var normalized = Normalize(word);
        if (normalized.Length == 0)
        {
            throw new ArgumentException("英文单词不能为空", nameof(word));
        }

        lock (_gate)
        {
            _entries[normalized] = new UserEnglishEntry(NmCompat.Clamp(count, 1, MaxCount), DateTimeOffset.Now);
        }
    }

    /// <summary>按使用次数降序快照，供查询时叠加用户词频。</summary>
    public IReadOnlyList<KeyValuePair<string, UserEnglishEntry>> Snapshot()
    {
        lock (_gate)
        {
            return _entries
                .OrderByDescending(pair => pair.Value.Count)
                .ThenByDescending(pair => pair.Value.UpdatedAt)
                .ToArray();
        }
    }

    private static string Normalize(string? word)
    {
        var normalized = word?.Trim().ToLowerInvariant() ?? string.Empty;
        return EnglishLexicon.IsValidWord(normalized) ? normalized : string.Empty;
    }

    private sealed class Payload
    {
        [JsonPropertyName("version")]
        public int Version { get; set; } = 1;

        [JsonPropertyName("words")]
        public Dictionary<string, UserEnglishEntry>? Words { get; set; } = new(StringComparer.Ordinal);
    }
}
