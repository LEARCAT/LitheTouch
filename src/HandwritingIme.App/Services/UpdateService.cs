using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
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
        // Win7 SP1 的 Schannel 默认可能只启用 TLS 1.0，Gitee / GitHub 已强制 TLS 1.2：
        // 不显式打开会导致启动检查与强制更新静默失败（网络不可达）。
        try
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }
        catch (Exception)
        {
            // 平台不支持时保留系统默认协议。
        }

        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("LitheTouch-Updater/0.1");
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public static string UpdatesDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LitheTouch",
        "Updates");

    /// <summary>当前运行的品牌 exe 路径，作为更新助手定位新版安装位置的优先候选。</summary>
    public static string CurrentExePath
    {
        get
        {
            var branded = Path.Combine(AppContext.BaseDirectory, "LitheTouch.exe");
            return File.Exists(branded) ? branded : NmCompat.ProcessPath;
        }
    }

    /// <summary>
    /// 只检查，不下载。两端互不阻塞，任一端的 Release 都能单独给出结果；
    /// 同时读取最近的 Release 列表，以识别「某历史版本被标记为强制更新」。
    /// </summary>
    public async Task<UpdateCheckResult> CheckAsync(string currentVersion, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));

        var giteeTask = TryFetchReleasesAsync(UpdateCatalog.GiteeReleasesUrl, gitee: true, timeout.Token);
        var githubTask = TryFetchReleasesAsync(UpdateCatalog.GitHubReleasesUrl, gitee: false, timeout.Token);
        await Task.WhenAll(giteeTask, githubTask).ConfigureAwait(true);

        return UpdateCatalog.EvaluateFromList(currentVersion, await giteeTask, await githubTask);
    }

    private async Task<IReadOnlyList<UpdateRelease>> TryFetchReleasesAsync(
        string url, bool gitee, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return Array.Empty<UpdateRelease>();
            }

            var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            return UpdateCatalog.ParseReleaseList(json, gitee);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TaskCanceledException)
        {
            return Array.Empty<UpdateRelease>();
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

        return await DownloadReleaseAsync(check.Release, progress, cancellationToken).ConfigureAwait(true);
    }

    /// <summary>用已选定的 Release 直接下载并校验，供强制更新复用检查结果，避免二次请求。</summary>
    public async Task<UpdateDownloadResult> DownloadReleaseAsync(
        UpdateRelease release,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var path = await DownloadAsync(release, progress, cancellationToken).ConfigureAwait(true);
            return new UpdateDownloadResult(
                $"已下载新版本 {release.Version}，即将退出旧版并安装",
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
        var installerUrl = release.InstallerUrl;
        if (string.IsNullOrWhiteSpace(installerUrl))
        {
            throw new IOException("该版本没有提供安装包下载地址");
        }

        Directory.CreateDirectory(UpdatesDirectory);
        var fileName = $"LitheTouchSetup-{release.Version}.exe";
        var target = Path.Combine(UpdatesDirectory, fileName);
        var temporary = target + ".part";

        // 下载中断、校验失败或落盘异常时统一清理 .part，避免残留半包占用磁盘并被误当作有效安装包。
        try
        {
            await DownloadFileAsync(installerUrl, temporary, progress, cancellationToken)
                .ConfigureAwait(false);

            var expected = await TryReadChecksumAsync(release.ChecksumUrl, cancellationToken).ConfigureAwait(false);
            if (expected is null)
            {
                throw new IOException("校验文件下载失败或格式不正确");
            }

            var actual = await ComputeSha256Async(temporary, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("安装包校验失败，已丢弃下载文件");
            }

            var info = new FileInfo(temporary);
            if (info.Length < 500_000)
            {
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
        catch
        {
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch (Exception)
            {
                // 清理失败不能覆盖原始下载 / 校验错误。
            }

            throw;
        }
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
        using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var destination = new FileStream(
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
            var read = await source.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            await destination.WriteAsync(buffer, 0, read, cancellationToken).ConfigureAwait(false);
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

            var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            return UpdateCatalog.ExtractChecksum(text);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    private static Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            81920,
            FileOptions.SequentialScan);
        return Task.FromResult(NmCompat.Sha256Hex(stream));
    }

    /// <summary>
    /// 启动助手后主程序才可退出。助手会等父进程真正结束，再静默运行安装包。
    /// </summary>
    public static Process? StartInstallerHelper(string installerPath)
    {
        var exe = CurrentExePath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            return null;
        }

        var helperExe = EnsureHelperExe(exe);
        var start = new ProcessStartInfo(helperExe)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory,
        };
        start.AddArgument("--apply-update");
        start.AddArgument(installerPath);
        start.AddArgument("--wait-pid");
        start.AddArgument(NmCompat.ProcessId.ToString());
        start.AddArgument("--launch");
        start.AddArgument(exe);
        return Process.Start(start);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(
        string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    /// <summary>
    /// 用同目录硬链接给更新助手起一个独立进程名。安装与旧版卸载都会执行
    /// taskkill /F /T /IM LitheTouch.exe，若助手同名会被连带杀掉（含它启动的安装进程），
    /// 导致安装后无人拉起新版；硬链接与 exe 共享内容、同目录 DLL 依赖不变，
    /// 清空安装目录时会被一并删除。文件系统不支持时回退原 exe。
    /// </summary>
    private static string EnsureHelperExe(string exe)
    {
        var helper = Path.Combine(
            Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory,
            "LitheTouchUpdateHelper.exe");
        try
        {
            if (File.Exists(helper))
            {
                File.Delete(helper);
            }

            if (CreateHardLink(helper, exe, IntPtr.Zero))
            {
                return helper;
            }
        }
        catch (Exception ex)
        {
            ErrorLog.AppendException("创建更新助手独立进程名失败，回退默认方式", ex);
        }

        return exe;
    }
}
