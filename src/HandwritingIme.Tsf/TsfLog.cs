using System.IO;

namespace HandwritingIme.Tsf;

/// <summary>轻量诊断日志：TSF 组件运行在宿主进程内，出问题只能靠落盘日志定位。</summary>
internal static class TsfLog
{
    private static readonly object Sync = new();

    public static void Write(string area, string message)
    {
        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LitheTouch");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "tsf.log");
            var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [pid={NmCompat.ProcessId}] {area}: {message}";
            lock (Sync)
            {
                File.AppendAllText(path, line + Environment.NewLine);
            }
        }
        catch (Exception)
        {
            // 日志失败绝不能影响宿主输入。
        }
    }
}
