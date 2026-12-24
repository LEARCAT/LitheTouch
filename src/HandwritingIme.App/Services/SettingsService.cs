using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Services;

/// <summary>
/// 设置持久化：%APPDATA%\LitheTouch\settings.json（轻格手写 / LitheTouch）。
/// 从旧版 HandwritingIme 目录平滑迁移：新目录首次不存在时，把旧的 json 复制过来。
/// 读取失败（文件损坏/无权限）时回退到默认设置，绝不让应用启动失败。
/// </summary>
public sealed class SettingsService
{
    public const string AppDataFolderName = "LitheTouch";
    private const string LegacyFolderName = "HandwritingIme";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new FloatingBallIconConverter(), new JsonStringEnumConverter() },
    };

    /// <summary>
    /// 图案枚举容错：旧版本保存的未知名称一律降级为默认图案，
    /// 避免设置文件反序列化失败而触发「设置损坏」提示。
    /// </summary>
    private sealed class FloatingBallIconConverter : JsonConverter<FloatingBallIcon>
    {
        public override FloatingBallIcon Read(ref Utf8JsonReader reader, Type typeToConvert,
            JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String
                && Enum.TryParse<FloatingBallIcon>(reader.GetString(), ignoreCase: true, out var named)
                && NmCompat.IsDefined(named))
            {
                return named;
            }

            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number)
                && NmCompat.IsDefined((FloatingBallIcon)number))
            {
                return (FloatingBallIcon)number;
            }

            return FloatingBallIcon.Default;
        }

        public override void Write(Utf8JsonWriter writer, FloatingBallIcon value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.ToString());
    }

    public SettingsService(string? settingsPath = null)
    {
        SettingsPath = settingsPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            AppDataFolderName,
            "settings.json");

        if (settingsPath is null)
        {
            MigrateFromLegacy();
        }
    }

    /// <summary>旧目录 HandwritingIme → 新目录 LitheTouch 的一次性迁移（不删除旧文件，可回退）。</summary>
    private void MigrateFromLegacy()
    {
        try
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var newDir = Path.Combine(appData, AppDataFolderName);
            var oldDir = Path.Combine(appData, LegacyFolderName);
            if (!Directory.Exists(oldDir) || !File.Exists(Path.Combine(oldDir, "settings.json")))
            {
                return;
            }

            Directory.CreateDirectory(newDir);
            foreach (var file in Directory.EnumerateFiles(oldDir, "*.json"))
            {
                var target = Path.Combine(newDir, Path.GetFileName(file));
                if (!File.Exists(target))
                {
                    File.Copy(file, target);
                }
            }
        }
        catch
        {
            // 迁移失败不影响启动：使用默认设置即可。
        }
    }

    public string SettingsPath { get; }

    /// <summary>最近一次加载失败的原因（用于界面提示），成功时为 null。</summary>
    public string? LastLoadError { get; private set; }

    public AppSettings Load()
    {
        LastLoadError = null;

        try
        {
            if (!File.Exists(SettingsPath))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(SettingsPath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (settings is null)
            {
                LastLoadError = "settings.json 内容为空，已使用默认设置";
                BackupCorruptFile();
                return new AppSettings();
            }

            return settings.Normalize();
        }
        catch (Exception ex)
        {
            LastLoadError = $"读取设置失败，已使用默认值：{ex.Message}";
            // 损坏的 JSON 会把每一次启动都拖进同一条错误；移到备份文件后再保存就能自愈。
            BackupCorruptFile();
            return new AppSettings();
        }
    }

    /// <summary>把读不出来的 settings.json 改名备份（.bad），避免下次启动重复失败。</summary>
    private void BackupCorruptFile()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return;
            }

            var backup = $"{SettingsPath}.bad-{DateTime.Now:yyyyMMddHHmmss}";
            NmCompat.MoveOverwrite(SettingsPath, backup);
            LastLoadError += $"；原文件已备份为 {Path.GetFileName(backup)}";
        }
        catch (Exception)
        {
            // 备份失败（无权限 / 文件被占用）时保持原样，至少本次已经回退到默认值。
        }
    }

    public bool Save(AppSettings settings)
    {
        NmCompat.ThrowIfNull(settings);

        try
        {
            var directory = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(settings.Normalize(), JsonOptions);
            File.WriteAllText(SettingsPath, json);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
