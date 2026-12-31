using System.IO;
using System.Text;
using System.Threading;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Services;

/// <summary>
/// 统一的诊断日志：%APPDATA%\LitheTouch\error.log。
/// 崩溃详情、启动降级原因、识别耗时都写到这里；写入失败一律静默，不影响输入。
///
/// 普通日志先进内存队列，由后台线程合并批量落盘：实测每次 File.AppendAllText
/// 约 1.33ms，连续打字每字 2~3 行会占用 UI 线程 2.7~4ms。异常日志仍会立即
/// Flush，确保崩溃前落盘；进程退出时也会 Flush。
/// </summary>
internal static class ErrorLog
{
    private static readonly object Gate = new();
    private static readonly Queue<string> Pending = new();
    private static bool _writing;
    private static bool _stopped;
    // 仅由 WriteLoop 线程访问：目录建过一次后不再每批日志重复 CreateDirectory；
    // 写入失败（例如目录被外部删除）时复位，下一批重新创建。
    private static bool _directoryReady;

    public static string DirectoryPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        SettingsService.AppDataFolderName);

    public static string FilePath { get; } = Path.Combine(DirectoryPath, "error.log");

    static ErrorLog()
    {
        var writer = new Thread(WriteLoop)
        {
            IsBackground = true,
            Name = "LitheTouch.LogWriter",
        };
        writer.Start();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();
    }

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
            Flush(); // 崩溃路径必须立刻落盘，不能等后台批量。
        }
        catch (Exception)
        {
            // 格式化失败也不能再抛：错误处理本身必须是最稳的一段代码。
        }
    }

    /// <summary>等待队列中的日志全部写入磁盘。</summary>
    public static void Flush()
    {
        lock (Gate)
        {
            Monitor.Pulse(Gate);
            while ((Pending.Count > 0 || _writing) && !_stopped)
            {
                Monitor.Wait(Gate, 50);
            }
        }
    }

    private static void Shutdown()
    {
        Flush();
        lock (Gate)
        {
            _stopped = true;
            Monitor.PulseAll(Gate);
        }
    }

    private static void AppendRaw(string text)
    {
        lock (Gate)
        {
            if (_stopped)
            {
                return;
            }

            Pending.Enqueue(text);
            Monitor.Pulse(Gate);
        }
    }

    private static void WriteLoop()
    {
        while (true)
        {
            lock (Gate)
            {
                while (Pending.Count == 0 && !_stopped)
                {
                    Monitor.Wait(Gate, 500);
                }

                if (Pending.Count == 0 && _stopped)
                {
                    return;
                }
            }

            // 合并同一次上屏紧随其后的 2~3 行，后台合并等待不影响 UI 线程。
            Thread.Sleep(5);

            string batch;
            lock (Gate)
            {
                if (Pending.Count == 0)
                {
                    continue;
                }

                var builder = new StringBuilder();
                while (Pending.Count > 0)
                {
                    builder.Append(Pending.Dequeue());
                }

                batch = builder.ToString();
                _writing = true;
            }

            try
            {
                if (!_directoryReady)
                {
                    Directory.CreateDirectory(DirectoryPath);
                    _directoryReady = true;
                }

                File.AppendAllText(FilePath, batch, Encoding.UTF8);
            }
            catch (Exception)
            {
                // 磁盘满 / 无权限 / 路径被占用：放弃写日志，下次重新确认目录。
                _directoryReady = false;
            }
            finally
            {
                lock (Gate)
                {
                    _writing = false;
                    Monitor.PulseAll(Gate);
                }
            }
        }
    }
}
