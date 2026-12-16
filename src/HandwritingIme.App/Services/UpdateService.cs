using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Services;

/// <summary>下载结果：installerPath 为 null 表示没有可用于安装的包。</summary>
public sealed record UpdateDownloadResult(string Message, string? InstallerPath);

/// <summary>
/// Windows 更新链路：Gitee / GitHub 双端探测 → 下载安装包 → SHA256 校验 →
/// 启动独立助手进程，等主程序退出后再静默安装并重新打开。
/// 网络不可达是常态，全部折叠成明确的中文提示，不抛给 UI。
/// </summary>
public sealed class UpdateService
{
    private readonly HttpClient _http;

    public UpdateService(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("LitheTouch-Updater/0.1");
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public static string UpdatesDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LitheTouch",
        "Updates");

    /// <summary>Inno Setup 按用户安装的默认位置；助手安装完成后从这里拉起新版。</summary>
    public static string InstalledExePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs",
        "LitheTouch",
        "LitheTouch.exe");

    /// <summary>只检查，不下载。两端互不阻塞，任一端的 Release 都能单独给出结果。</summary>
    public async Task<UpdateCheckResult> CheckAsync(string currentVersion, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));

        var giteeTask = TryFetchReleaseAsync(UpdateCatalog.GiteeLatestUrl, gitee: true, timeout.Token);
        var githubTask = TryFetchReleaseAsync(UpdateCatalog.GitHubLatestUrl, gitee: false, timeout.Token);
        await Task.WhenAll(giteeTask, githubTask).ConfigureAwait(true);

        return UpdateCatalog.Evaluate(currentVersion, await giteeTask, await githubTask);
    }

    private async Task<UpdateRelease?> TryFetchReleaseAsync(string url, bool gitee, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return UpdateCatalog.ParseReleaseResponse(json, gitee);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TaskCanceledException)
        {
            return null;
        }
    }

    /// <summary>菜单点击：检查 → 下载 → 校验。组装文案交给纯逻辑，UI 只显示结果。</summary>
    public async Task<UpdateDownloadResult> PrepareAsync(
        string currentVersion,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var check = await CheckAsync(currentVersion, cancellationToken).ConfigureAwait(true);
        if (check.Status != UpdateCheckStatus.NewVersion || check.Release is null)
        {
            return new UpdateDownloadResult(check.Message, null);
        }

        try
        {
            var path = await DownloadAsync(check.Release, progress, cancellationToken).ConfigureAwait(true);
            return new UpdateDownloadResult(
                $"已下载新版本 {check.Release.Version}，即将退出旧版并安装",
                path);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
                                       or OperationCanceledException or TaskCanceledException)
        {
            return new UpdateDownloadResult($"下载更新失败：{ex.Message}", null);
        }
    }

    private async Task<string> DownloadAsync(
        UpdateRelease release,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(release.InstallerUrl))
        {
            throw new IOException("该版本没有提供安装包下载地址");
        }

        Directory.CreateDirectory(UpdatesDirectory);
        var fileName = $"LitheTouchSetup-{release.Version}.exe";
        var target = Path.Combine(UpdatesDirectory, fileName);
        var temporary = target + ".part";

        await DownloadFileAsync(release.InstallerUrl, temporary, progress, cancellationToken)
            .ConfigureAwait(false);

        var expected = await TryReadChecksumAsync(release.ChecksumUrl, cancellationToken).ConfigureAwait(false);
        if (expected is null)
        {
            File.Delete(temporary);
            throw new IOException("校验文件下载失败或格式不正确");
        }

        var actual = await ComputeSha256Async(temporary, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(temporary);
            throw new IOException("安装包校验失败，已丢弃下载文件");
        }

        var info = new FileInfo(temporary);
        if (info.Length < 500_000)
        {
            File.Delete(temporary);
            throw new IOException("安装包文件过小，可能不是有效的程序");
        }

        if (File.Exists(target))
        {
            File.Delete(target);
        }

        File.Move(temporary, target);
        progress?.Report(100);
        return target;
    }

    private async Task DownloadFileAsync(
        string url,
        string target,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var destination = new FileStream(
            target,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            81920,
            FileOptions.Asynchronous);

        var buffer = new byte[81920];
        long received = 0;
        var lastPercent = -1;
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            received += read;
            if (total is > 0 && progress is not null)
            {
                var percent = (int)Math.Min(99, received * 100 / total.Value);
                if (percent != lastPercent)
                {
                    lastPercent = percent;
                    progress.Report(percent);
                }
            }
        }
    }

    private async Task<string?> TryReadChecksumAsync(string? url, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        try
        {
            using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return UpdateCatalog.ExtractChecksum(text);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            81920,
            FileOptions.Asynchronous);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    /// <summary>
    /// 启动助手后主程序才可退出。助手会等父进程真正结束，再静默运行安装包。
    /// </summary>
    public static Process? StartInstallerHelper(string installerPath)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            exe = Path.Combine(AppContext.BaseDirectory, "LitheTouch.exe");
        }

        if (!File.Exists(exe))
        {
            exe = Path.Combine(AppContext.BaseDirectory, "LitheTouch.exe");
        }

        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory,
        };
        start.ArgumentList.Add("--apply-update");
        start.ArgumentList.Add(installerPath);
        start.ArgumentList.Add("--wait-pid");
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        start.ArgumentList.Add("--launch");
        start.ArgumentList.Add(InstalledExePath);
        return Process.Start(start);
    }
}
