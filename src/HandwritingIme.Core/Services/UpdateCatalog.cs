using System.Text.Json;

namespace HandwritingIme.Core.Services;

/// <summary>远端 Release 中的安装包信息。Version 为去掉 v 前缀的纯三段版本号。</summary>
/// <param name="HasAsset">Release 是否附带了真实安装包附件；仅版本探测到、无附件时为 false。</param>
public sealed record UpdateRelease(
    string Version,
    string? InstallerUrl,
    string? ChecksumUrl,
    string Notes,
    bool HasAsset = true,
    bool IsForced = false);

public enum UpdateCheckStatus
{
    NewVersion,
    UpToDate,
    Unavailable,
}

/// <summary>一次检查结果：文案直接可给用户看，Release 仅在发现新版本时非空。</summary>
public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    string Message,
    UpdateRelease? Release,
    string? RemoteVersion,
    bool IsForced = false);

/// <summary>
/// 与 LitheScape / LitheZones 对齐的更新探测纯逻辑：
/// Gitee 与 GitHub 两端都查，版本取较高者，平手优先 Gitee；
/// 版本无法解析时保守判为「不更新」，网络取不到时与「已是最新」明确区分。
/// </summary>
public static class UpdateCatalog
{
    public const string GiteeRepo = "learcat/LitheTouch";
    public const string GitHubRepo = "LEARCAT/LitheTouch";

    public const string UpToDatePrefix = "已是最新版本";
    public const string UnavailableMessage = "暂时无法连接更新服务器";

    /// <summary>
    /// 发行版正文中出现此标记时，该版本被标记为「强制更新」：
    /// 所有低于该版本的客户端启动后自动下载安装，无需用户手动点击「软件更新」。
    /// 放在 HTML 注释里，不影响 Gitee / GitHub 页面展示。
    /// </summary>
    public const string ForceUpdateMarker = "<!-- lithetouch:force-update -->";

    public static string GiteeLatestUrl =>
        $"https://gitee.com/api/v5/repos/{GiteeRepo}/releases/latest";

    public static string GitHubLatestUrl =>
        $"https://api.github.com/repos/{GitHubRepo}/releases/latest";

    // Gitee 默认按创建时间升序返回（per_page=10 会漏掉最新发行版），必须显式 direction=desc。
    public static string GiteeReleasesUrl =>
        $"https://gitee.com/api/v5/repos/{GiteeRepo}/releases?per_page=10&direction=desc";

    public static string GitHubReleasesUrl =>
        $"https://api.github.com/repos/{GitHubRepo}/releases?per_page=10&direction=desc";

    /// <summary>解析 v0.1.2 / 0.1.2-beta 这类版本号，只取前三段前导数字。</summary>
    public static Version? ParseVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim().TrimStart('v', 'V');
        var parts = text.Split('.');
        if (parts.Length < 3)
        {
            return null;
        }

        var numbers = new int[3];
        for (var i = 0; i < 3; i++)
        {
            var digits = new string(parts[i].TakeWhile(NmCompat.IsAsciiDigit).ToArray());
            if (!int.TryParse(digits, out numbers[i]))
            {
                return null;
            }
        }

        return new Version(numbers[0], numbers[1], numbers[2]);
    }

    public static bool IsNewer(string? latest, string? current)
    {
        var a = ParseVersion(latest);
        var b = ParseVersion(current);
        return a is not null && b is not null && a > b;
    }

    /// <summary>
    /// 两端 Release 取较高版本；版本相同时优先「带真实安装包附件」的一端，
    /// 避免 Gitee 仅有版本探测（无附件）却盖住 GitHub 上真正可下载的包。
    /// </summary>
    public static UpdateRelease? PickRelease(UpdateRelease? gitee, UpdateRelease? github)
    {
        if (gitee is null || github is null)
        {
            return gitee ?? github;
        }

        var gv = ParseVersion(gitee.Version) ?? new Version(0, 0, 0);
        var hv = ParseVersion(github.Version) ?? new Version(0, 0, 0);

        UpdateRelease primary;
        UpdateRelease fallback;
        if (gv > hv)
        {
            primary = gitee; fallback = github;
        }
        else if (hv > gv)
        {
            primary = github; fallback = gitee;
        }
        else if (!gitee.HasAsset && github.HasAsset)
        {
            // 版本相同但 Gitee 只有版本探测、GitHub 有真实附件时，选 GitHub。
            primary = github; fallback = gitee;
        }
        else
        {
            primary = gitee; fallback = github;
        }

        // 选中端缺下载地址时用另一端补齐。
        if (primary.InstallerUrl is null && fallback.InstallerUrl is not null)
        {
            return new UpdateRelease(
                primary.Version,
                fallback.InstallerUrl,
                primary.ChecksumUrl ?? fallback.ChecksumUrl,
                string.IsNullOrWhiteSpace(primary.Notes) ? fallback.Notes : primary.Notes,
                primary.HasAsset || fallback.HasAsset,
                primary.IsForced || fallback.IsForced);
        }
        return primary;
    }

    /// <summary>从 Gitee / GitHub 的 releases/latest JSON 解析安装包与更新说明。</summary>
    /// <param name="gitee">来源端：影响无附件时的标准下载地址兜底（Gitee / GitHub 仓库不同）。</param>
    public static UpdateRelease? ParseReleaseResponse(string? json, bool gitee = true)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!root.TryGetProperty("tag_name", out var tagElement) ||
                tagElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var version = tagElement.GetString()?.Trim().TrimStart('v', 'V') ?? string.Empty;
            if (version.Length == 0)
            {
                return null;
            }

            var notes = root.TryGetProperty("body", out var body) &&
                        body.ValueKind == JsonValueKind.String
                ? body.GetString() ?? string.Empty
                : string.Empty;

            string? installerUrl = null;
            string? checksumUrl = null;
            if (root.TryGetProperty("assets", out var assets) &&
                assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (!asset.TryGetProperty("name", out var nameElement) ||
                        nameElement.ValueKind != JsonValueKind.String ||
                        !asset.TryGetProperty("browser_download_url", out var urlElement) ||
                        urlElement.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var name = nameElement.GetString() ?? string.Empty;
                    var url = urlElement.GetString();
                    if (string.IsNullOrWhiteSpace(url))
                    {
                        continue;
                    }

                    if (checksumUrl is null && name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                    {
                        checksumUrl = url;
                    }
                    else if (installerUrl is null &&
                             name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                             name.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                    {
                        installerUrl = url;
                    }
                }
            }

            var hasAsset = installerUrl is not null;
            installerUrl ??= StandardInstallerUrl(version, gitee);
            checksumUrl ??= StandardChecksumUrl(version, gitee);
            return new UpdateRelease(version, installerUrl, checksumUrl, notes, hasAsset, IsForcedUpdate(notes));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string StandardInstallerUrl(string version, bool gitee)
    {
        var host = gitee ? "gitee.com" : "github.com";
        var repo = gitee ? GiteeRepo : GitHubRepo;
        return $"https://{host}/{repo}/releases/download/v{version}/LitheTouchSetup-{version}.exe";
    }

    public static string StandardChecksumUrl(string version, bool gitee)
    {
        return StandardInstallerUrl(version, gitee) + ".sha256";
    }

    /// <summary>判断发行版正文是否把该版本标记为强制更新。</summary>
    public static bool IsForcedUpdate(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
        {
            return false;
        }

        if (notes.Contains(ForceUpdateMarker, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // 兼容人工在 Release 正文里直接写「强制更新：是」/「force-update: true」。
        foreach (var line in notes.Split('\n'))
        {
            var text = line.Trim().TrimStart('-', '*', '#').Trim();
            if (text.StartsWith("强制更新", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("force-update", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("force_update", StringComparison.OrdinalIgnoreCase))
            {
                var colon = text.IndexOfAny(new[] { '：', ':', '=' });
                if (colon < 0)
                {
                    return true;
                }

                var value = text[(colon + 1)..].Trim().TrimEnd('。', '.').ToLowerInvariant();
                if (value is "是" or "true" or "yes" or "1" or "开启" or "必须")
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>解析 /releases 列表接口（Gitee / GitHub 字段一致）。</summary>
    public static IReadOnlyList<UpdateRelease> ParseReleaseList(string? json, bool gitee = true)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<UpdateRelease>();
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<UpdateRelease>();
            }

            var list = new List<UpdateRelease>();
            foreach (var element in document.RootElement.EnumerateArray())
            {
                var parsed = ParseReleaseResponse(element.GetRawText(), gitee);
                if (parsed is not null)
                {
                    list.Add(parsed);
                }
            }

            return list;
        }
        catch (JsonException)
        {
            return Array.Empty<UpdateRelease>();
        }
    }

    /// <summary>
    /// 在所有高于当前版本的 Release 中寻找「强制更新」标记，取其中最高版本。
    /// 即使之后又发布了非强制的新版本，旧版本仍会被强制升级到至少该强制版本。
    /// </summary>
    public static UpdateRelease? FindForcedUpdate(string currentVersion, IEnumerable<UpdateRelease> releases)
    {
        UpdateRelease? best = null;
        foreach (var release in releases)
        {
            if (!release.IsForced || !IsNewer(release.Version, currentVersion))
            {
                continue;
            }

            if (best is null || ParseVersion(release.Version) > ParseVersion(best.Version))
            {
                best = release;
            }
        }

        return best;
    }

    /// <summary>用两端 /releases 列表统一评估：取最高版本，并识别是否存在强制更新。</summary>
    public static UpdateCheckResult EvaluateFromList(
        string currentVersion,
        IReadOnlyList<UpdateRelease> gitee,
        IReadOnlyList<UpdateRelease> github)
    {
        var all = gitee.Concat(github).ToArray();
        if (all.Length == 0)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Unavailable, UnavailableMessage, null, null);
        }

        var primary = PickRelease(gitee.FirstOrDefault(), github.FirstOrDefault());
        // 列表不一定按版本号排序：版本号优先，同版本优先带真实安装包附件的一端，
        // 避免「仅有版本探测、无附件」的条目盖住另一端可下载的安装包。
        foreach (var candidate in all)
        {
            if (IsBetterRelease(candidate, primary))
            {
                primary = candidate;
            }
        }

        if (primary is null || !IsNewer(primary.Version, currentVersion))
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.UpToDate,
                $"{UpToDatePrefix} v{currentVersion}",
                null,
                primary?.Version);
        }

        var forced = FindForcedUpdate(currentVersion, all);
        return new UpdateCheckResult(
            UpdateCheckStatus.NewVersion,
            FormatHint(primary, forced is not null),
            primary,
            primary.Version,
            forced is not null);
    }

    /// <summary>版本更高者优先；同版本按「真实附件 → 下载地址 → 强制标记」择优。</summary>
    private static bool IsBetterRelease(UpdateRelease candidate, UpdateRelease? current)
    {
        var candidateVersion = ParseVersion(candidate.Version);
        if (candidateVersion is null)
        {
            return false;
        }

        if (current is null)
        {
            return true;
        }

        var currentVersion = ParseVersion(current.Version);
        if (currentVersion is null || candidateVersion > currentVersion)
        {
            return true;
        }
        if (candidateVersion < currentVersion)
        {
            return false;
        }

        if (candidate.HasAsset != current.HasAsset)
        {
            return candidate.HasAsset;
        }
        if ((candidate.InstallerUrl is not null) != (current.InstallerUrl is not null))
        {
            return candidate.InstallerUrl is not null;
        }
        return candidate.IsForced && !current.IsForced;
    }

    public static UpdateCheckResult Evaluate(string currentVersion, UpdateRelease? gitee, UpdateRelease? github)
    {
        var release = PickRelease(gitee, github);
        if (release is null)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Unavailable, UnavailableMessage, null, null);
        }

        if (!IsNewer(release.Version, currentVersion))
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.UpToDate,
                $"{UpToDatePrefix} v{currentVersion}",
                null,
                release.Version);
        }

        var forced = release.IsForced || FindForcedUpdate(currentVersion, new[] { gitee, github }.OfType<UpdateRelease>()) is not null;
        return new UpdateCheckResult(
            UpdateCheckStatus.NewVersion,
            FormatHint(release, forced),
            release,
            release.Version,
            forced);
    }

    /// <summary>从更新说明里摘第一条变更项，避免把标题行重复念一遍。</summary>
    public static string ReleaseBrief(UpdateRelease release)
    {
        var lines = (release.Notes ?? string.Empty)
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();

        var brief = lines.FirstOrDefault(line => line.StartsWith("-") || line.StartsWith("*"))
                    ?? lines.FirstOrDefault(line => !line.Contains("LitheTouch", StringComparison.OrdinalIgnoreCase))
                    ?? string.Empty;

        var briefChars = brief
            .TrimStart('-', '*')
            .Trim()
            .TrimEnd('.', '。', '；', ';', '！', '!')
            .Take(60)
            .ToArray();
        return new string(briefChars);
    }

    public static string FormatHint(UpdateRelease release, bool isForced = false)
    {
        var brief = ReleaseBrief(release);
        var head = string.IsNullOrWhiteSpace(brief)
            ? $"发现新版本 {release.Version}"
            : $"发现新版本 {release.Version}：{brief}";
        return isForced
            ? $"{head}。此版本为强制更新，启动后将自动下载安装。"
            : $"{head}。点击托盘菜单「软件更新」下载安装。";
    }

    /// <summary>从 .sha256 文件文本中取第一个 64 位十六进制串。</summary>
    public static string? ExtractChecksum(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        foreach (var token in text.Split(new[] { ' ', '\t', '\r', '\n', ':', '=' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Length == 64 && token.All(Uri.IsHexDigit))
            {
                return token.ToUpperInvariant();
            }
        }

        return null;
    }
}
