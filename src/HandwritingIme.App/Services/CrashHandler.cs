using System.Windows;
using System.Windows.Threading;
using HandwritingIme.App.Views;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Services;

/// <summary>
/// 全局未处理异常捕获：UI 线程、非 UI 线程、未观察的 Task 异常三条路径。
/// 所有异常都会把完整详情（类型 / Message / StackTrace / InnerException）追加到 error.log，
/// UI 线程异常另外弹一个可复制的详情窗，并标记为已处理，避免进程直接消失。
/// </summary>
internal static class CrashHandler
{
    private static CrashReportWindow? _window;
    private static bool _showing;
    private static int _pendingExitCode = int.MinValue;

    /// <summary>尽早安装（App 构造函数里），这样 XAML 加载阶段的异常也能落盘。</summary>
    public static void Install(Application application)
    {
        try
        {
            application.DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        }
        catch (Exception ex)
        {
            ErrorLog.AppendException("安装全局异常处理器失败", ex);
        }
    }

    /// <summary>记录异常；可选弹出详情窗。任何情况下都不向外抛异常。</summary>
    public static void Report(string source, Exception exception, bool showWindow)
    {
        try
        {
            ErrorLog.AppendException(source, exception);

            if (showWindow)
            {
                ShowWindow(source, exception);
            }
        }
        catch (Exception)
        {
            // 异常处理路径本身必须绝对安全。
        }
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Report("DispatcherUnhandledException", e.Exception, showWindow: true);

        // UI 线程的单个事件处理器异常不再终止进程；后续异常仍会继续进入这里并被记录。
        e.Handled = true;
    }

    /// <summary>
    /// 致命启动失败时用：等用户看完 / 复制完详情窗再退出进程，
    /// 避免详情窗刚弹出来就被 Shutdown 关掉。
    /// </summary>
    public static void ShutdownAfterReport(int exitCode)
    {
        var application = Application.Current;
        if (application is null)
        {
            Environment.Exit(exitCode);
            return;
        }

        if (_window is null)
        {
            // 详情窗没建出来（或已关闭）：直接退出即可。
            application.Shutdown(exitCode);
            return;
        }

        _pendingExitCode = exitCode;
        _window.Closed += (_, _) => application.Shutdown(_pendingExitCode);
    }

    private static void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var exception = e.ExceptionObject as Exception
            ?? new InvalidOperationException(e.ExceptionObject?.ToString() ?? "未知异常对象");

        // 非 UI 线程的未处理异常：终结进程前先把详情落盘。
        Report($"AppDomain.UnhandledException(IsTerminating={e.IsTerminating})", exception, showWindow: false);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        // 未观察的 Task 异常（后台词库加载 / 语音探测等）：记录后标记为已观察，避免终结进程。
        Report("TaskScheduler.UnobservedTaskException", e.Exception, showWindow: false);
        e.SetObserved();
    }

    private static void ShowWindow(string source, Exception exception)
    {
        if (_showing)
        {
            // 详情窗自身的渲染异常导致的重入：只写日志，不再弹窗。
            return;
        }

        var application = Application.Current;
        if (application is null)
        {
            return;
        }

        if (!application.Dispatcher.CheckAccess())
        {
            application.Dispatcher.BeginInvoke(
                DispatcherPriority.Normal,
                new Action(() => ShowWindow(source, exception)));
            return;
        }

        _showing = true;
        try
        {
            if (_window is not null)
            {
                // 已经有一个详情窗：追加内容，避免弹出一堆同样的窗口。
                _window.AppendReport(source, exception);
                if (_window.WindowState == WindowState.Minimized)
                {
                    _window.WindowState = WindowState.Normal;
                }

                _window.Activate();
                return;
            }

            var window = new CrashReportWindow(source, exception, ErrorLog.FilePath);
            window.Closed += (_, _) => _window = null;
            _window = window;
            window.Show();
        }
        catch (Exception ex)
        {
            // 详情窗本身都建不出来时（例如 XAML 资源全挂），退化为系统消息框。
            _window = null;
            ErrorLog.AppendException("崩溃详情窗创建失败", ex);
            try
            {
                MessageBox.Show(
                    CrashReport.Build(source, exception),
                    "轻格手写 - 未处理异常",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch (Exception)
            {
                // 彻底无法提示时至少有 error.log。
            }
        }
        finally
        {
            _showing = false;
        }
    }
}
