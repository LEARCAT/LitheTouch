using System.Diagnostics;
using System.IO;

namespace HandwritingIme.App.Services;

/// <summary>
/// --apply-update 助手流程。主程序退出后由这个独立进程安装新版，
/// 避免 Windows 上「旧exe仍在运行就被覆盖」导致更新失败。
/// </summary>
public static class UpdateHelper
{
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

        if (int.TryParse(waitPid, out var parentPid) && parentPid > 0)
        {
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
            File.Delete(installer);
        }
        catch (Exception ex)
        {
            ErrorLog.AppendException("更新助手：安装过程异常", ex);
            return;
        }

        if (!string.IsNullOrWhiteSpace(launch) && File.Exists(launch))
        {
            try
            {
                Process.Start(new ProcessStartInfo(launch) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ErrorLog.AppendException("更新助手：启动新版失败", ex);
            }
        }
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
