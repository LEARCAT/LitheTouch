using System.IO;
using System.Text;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Services;

/// <summary>
/// 统一的诊断日志：%APPDATA%\LitheTouch\error.log。
/// 崩溃详情、启动降级原因、识别耗时都写到这里；写入失败一律静默，不影响输入。
/// </summary>
internal static class ErrorLog
{
    private static readonly object Gate = new();

    public static string DirectoryPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        SettingsService.AppDataFolderName);

    public static string FilePath { get; } = Path.Combine(DirectoryPath, "error.log");

    /// <summary>追加一行普通诊断日志（PadViewModel.DiagnosticLog 注入用）。</summary>
    public static void AppendLine(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        AppendRaw($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
    }

    /// <summary>追加一条完整的异常详情（类型 / Message / StackTrace / InnerException）。</summary>
    public static void AppendException(string source, Exception exception)
    {
        try
        {
            AppendRaw(CrashReport.Build(source, exception));
        }
        catch (Exception)
        {
            // 格式化失败也不能再抛：错误处理本身必须是最稳的一段代码。
        }
    }

    private static void AppendRaw(string text)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(DirectoryPath);
                File.AppendAllText(FilePath, text, Encoding.UTF8);
            }
        }
        catch (Exception)
        {
            // 磁盘满 / 无权限 / 路径被占用：放弃写日志。
        }
    }
}
