using System.Text.Json;
using System.Text.Json.Serialization;

namespace HandwritingIme.Core.Services;

/// <summary>用户词条：自造词 + 输入次数。</summary>
public sealed record UserPinyinEntry(
    [property: JsonPropertyName("pinyin")] string Pinyin,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("updatedAt")] DateTimeOffset UpdatedAt);

/// <summary>
/// 用户词频 / 自造词本地持久化（JSON）。
/// 默认位于 %APPDATA%\HandwritingIme\user-pinyin.json；Core 不依赖 Win32，
/// 路径由调用方注入，便于在 Linux 上单测。
/// </summary>
public sealed class UserPinyinDictionary
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, UserPinyinEntry> _entries = new(StringComparer.Ordinal);
    private readonly string? _path;
    // 排序快照按写入失效：连续打字时每敲一个字母都会查用户词，避免每次按键全量排序。
    private IReadOnlyList<KeyValuePair<string, UserPinyinEntry>>? _snapshotCache;

    public UserPinyinDictionary(string? path = null)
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
            _snapshotCache = null;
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
                        if (!string.IsNullOrWhiteSpace(pair.Key) && pair.Value is not null)
                        {
                            _entries[pair.Key] = pair.Value;
                        }
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                LastError = $"读取用户词库失败，已从空词库开始：{ex.Message}";
                _entries.Clear();
                _snapshotCache = null;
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

                var json = JsonSerializer.Serialize(new Payload { Version = 1, Words = new Dictionary<string, UserPinyinEntry>(_entries) }, JsonOptions);
                var temporary = _path + ".tmp";
                File.WriteAllText(temporary, json);
                NmCompat.MoveOverwrite(temporary, _path);
                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                LastError = $"写入用户词库失败：{ex.Message}";
                return false;
            }
        }
    }

    public int GetCount(string? word)
    {
        if (string.IsNullOrWhiteSpace(word))
        {
            return 0;
        }

        lock (_gate)
        {
            return _entries.TryGetValue(word, out var entry) ? entry.Count : 0;
        }
    }

    /// <summary>记录一次上屏：已有词条累加次数，没有则创建（可同时记录自造词读音）。</summary>
    public void RecordCommit(string? word, string? pinyin = null)
    {
        if (string.IsNullOrWhiteSpace(word))
        {
            return;
        }

        lock (_gate)
        {
            if (_entries.TryGetValue(word, out var entry))
            {
                var pinyinValue = string.IsNullOrWhiteSpace(entry.Pinyin) && !string.IsNullOrWhiteSpace(pinyin)
                    ? pinyin!
                    : entry.Pinyin;
                _entries[word] = entry with { Count = entry.Count + 1, Pinyin = pinyinValue, UpdatedAt = DateTimeOffset.Now };
            }
            else
            {
                _entries[word] = new UserPinyinEntry(pinyin ?? string.Empty, 1, DateTimeOffset.Now);
            }

            _snapshotCache = null;
        }
    }

    /// <summary>添加/更新自造词（供设置界面或外部工具调用）。</summary>
    public void AddWord(string word, string pinyin, int count = 1)
    {
        if (string.IsNullOrWhiteSpace(word))
        {
            throw new ArgumentException("词不能为空", nameof(word));
        }

        lock (_gate)
        {
            _entries[word] = new UserPinyinEntry(pinyin ?? string.Empty, Math.Max(1, count), DateTimeOffset.Now);
            _snapshotCache = null;
        }
    }

    public IReadOnlyList<KeyValuePair<string, UserPinyinEntry>> Snapshot()
    {
        lock (_gate)
        {
            return _snapshotCache ??= _entries.OrderByDescending(pair => pair.Value.Count).ToArray();
        }
    }

    private sealed class Payload
    {
        [JsonPropertyName("version")]
        public int Version { get; set; } = 1;

        [JsonPropertyName("words")]
        public Dictionary<string, UserPinyinEntry>? Words { get; set; } = new(StringComparer.Ordinal);
    }
}
