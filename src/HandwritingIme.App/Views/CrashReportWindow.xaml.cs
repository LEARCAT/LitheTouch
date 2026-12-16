using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Views;

/// <summary>
/// 未处理异常详情窗：可滚动的完整日志（类型 / Message / StackTrace / InnerException），
/// 支持一键复制，用来替代原来只有一行消息的系统 MessageBox。
/// </summary>
public partial class CrashReportWindow : Window
{
    private readonly StringBuilder _details = new();
    private readonly string _logPath;

    public CrashReportWindow(string source, Exception exception, string logPath)
    {
        InitializeComponent();

        _logPath = logPath;
        LogPathText.Text = $"日志：{logPath}";
        AppendReport(source, exception);
    }

    /// <summary>追加一条异常详情；窗口已打开时再次崩溃不会弹出第二个窗口，而是追加到这里。</summary>
    public void AppendReport(string source, Exception exception)
    {
        var text = CrashReport.Build(source, exception);
        _details.Append(text).AppendLine();

        DetailsBox.Text = _details.ToString();
        DetailsBox.ScrollToHome();

        SummaryText.Text = $"{source}：{exception.GetType().FullName}{Environment.NewLine}{exception.Message}";
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(DetailsBox.Text);
        }
        catch (Exception)
        {
            // 剪贴板被其他进程占用时，SetDataObject 会重试并持久化内容。
            try
            {
                Clipboard.SetDataObject(DetailsBox.Text, copy: true);
            }
            catch (Exception)
            {
                // 连剪贴板都不可用时，用户仍可在文本框里手动 Ctrl+A / Ctrl+C。
            }
        }
    }

    private void OnOpenLogFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var directory = Path.GetDirectoryName(_logPath);
            if (string.IsNullOrEmpty(directory))
            {
                return;
            }

            Directory.CreateDirectory(directory);
            Process.Start(new ProcessStartInfo
            {
                FileName = directory,
                UseShellExecute = true,
            });
        }
        catch (Exception)
        {
            // 资源管理器打不开时不影响查看 / 复制详情。
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
