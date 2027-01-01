using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace HandwritingIme.App.Services;

/// <summary>
/// --apply-update 助手流程。主程序退出后由这个独立进程安装新版，
/// 避免 Windows 上「旧exe仍在运行就被覆盖」导致更新失败。
/// 新版自启动由安装包 [Run] 负责；助手只在 [Run] 未触发时按实际安装位置兜底拉起。
/// </summary>
public static class UpdateHelper
{
    private const string UninstallSubKey =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6B9E3A8E-4D4C-4B7A-9F31-D5A2E6F0C7B1}_is1";
    private const string ExeName = "LitheTouch.exe";

    public static async Task RunAsync(string[] args)
    {
        var installer = FindValue(args, "--apply-update");
        var launch = FindValue(args, "--launch");
        var waitPid = FindValue(args, "--wait-pid");

        if (string.IsNullOrWhiteSpace(installer) || !File.Exists(installer))
        {
            ErrorLog.AppendLine("更新助手：找不到下载的安装包");
            return;
        }

        var parentPid = 0;
        if (int.TryParse(waitPid, out var pid) && pid > 0)
        {
            parentPid = pid;
            await WaitForExitAsync(parentPid).ConfigureAwait(false);
        }

        try
        {
            var install = new ProcessStartInfo(installer)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(installer) ?? Path.GetTempPath(),
            };
            // Inno Setup 静默安装参数：不弹确认、不重启、不显示进度窗口。
            install.AddArgument("/VERYSILENT");
            install.AddArgument("/NORESTART");
            install.AddArgument("/SP-");
            install.AddArgument("/SUPPRESSMSGBOXES");
            // 传旧主进程 PID，让安装包只结束旧实例：
            // 若助手回退为与主程序同名，可据此精确区分，避免误判进程身份。
            if (parentPid > 0)
            {
                install.AddArgument($"/OLDPID={parentPid}");
            }

            using var process = Process.Start(install);
            if (process is not null)
            {
                await process.WaitForExitAsync().ConfigureAwait(false);
            }

            if (process is null || process.ExitCode != 0)
            {
                ErrorLog.AppendLine($"更新助手：安装失败，退出码 {process?.ExitCode.ToString() ?? "未知"}");
                return;
            }

            ErrorLog.AppendLine("更新助手：安装完成");
            try
            {
                File.Delete(installer);
            }
            catch (Exception ex)
            {
                ErrorLog.AppendException("更新助手：删除下载缓存失败", ex);
            }
        }
        catch (Exception ex)
        {
            ErrorLog.AppendException("更新助手：安装过程异常", ex);
            return;
        }

        // 给安装包 [Run] 启动的新版留出出现时间，避免重复拉起触发单实例提示。
        await Task.Delay(600).ConfigureAwait(false);
        if (IsMainAppRunning())
        {
            ErrorLog.AppendLine("更新助手：新版已启动");
            return;
        }

        var exe = ResolveLaunchPath(launch);
        if (exe is null)
        {
            ErrorLog.AppendLine("更新助手：找不到新版程序，无法自启动");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe),
            });
            ErrorLog.AppendLine($"更新助手：已启动新版 {exe}");
        }
        catch (Exception ex)
        {
            ErrorLog.AppendException("更新助手：启动新版失败", ex);
        }
    }

    /// <summary>按「实际安装位置 → 旧版运行路径 → 已知默认目录」定位新版 exe。</summary>
    public static string? ResolveLaunchPath(string? preferred)
    {
        foreach (var path in EnumerateCandidates(preferred))
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    private static IEnumerable<string?> EnumerateCandidates(string? preferred)
    {
        // 安装程序写入的卸载注册表键最权威：官方版在 D:\LitheSoft\LitheTouch（旧版可能在 D:\LitheTouch），
        // 社区版在 %LOCALAPPDATA%。
        foreach (var path in FromUninstallRegistry())
        {
            yield return path;
        }

        if (!string.IsNullOrWhiteSpace(preferred))
        {
            yield return preferred;
        }

        yield return Path.Combine("D:\\", "LitheSoft", "LitheTouch", ExeName);
        yield return Path.Combine("D:\\", "LitheTouch", ExeName);
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "LitheSoft", "LitheTouch", ExeName);
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "LitheTouch", ExeName);
    }

    private static IEnumerable<string> FromUninstallRegistry()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var subKey = baseKey.OpenSubKey(UninstallSubKey);
            var exe = ReadUninstallExe(subKey);
            if (exe is not null)
            {
                yield return exe;
            }
        }

        using var userKey = Registry.CurrentUser.OpenSubKey(UninstallSubKey);
        var userExe = ReadUninstallExe(userKey);
        if (userExe is not null)
        {
            yield return userExe;
        }
    }

    private static string? ReadUninstallExe(RegistryKey? key)
    {
        var cmd = key?.GetValue("UninstallString") as string;
        var trimmed = cmd?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        var dir = Path.GetDirectoryName(trimmed);
        return string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, ExeName);
    }

    private static bool IsMainAppRunning()
    {
        var selfId = Process.GetCurrentProcess().Id;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)))
        {
            using (process)
            {
                if (process.Id != selfId)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string? FindValue(string[] args, string flag)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1].Trim('"');
            }
        }

        return null;
    }

    private static async Task WaitForExitAsync(int pid)
    {
        try
        {
            using var parent = Process.GetProcessById(pid);
            await parent.WaitForExitAsync().ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            // 父进程已经退出。
        }
        catch (InvalidOperationException)
        {
            // 进程对象不可等待，直接继续。
        }
    }
}
