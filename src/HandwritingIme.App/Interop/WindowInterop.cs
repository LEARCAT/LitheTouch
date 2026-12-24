using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using HandwritingIme.Core.Models;

namespace HandwritingIme.App.Interop;

/// <summary>
/// 窗口样式 / 显示器 / 前台窗口 / 权限相关的薄封装。
/// 所有调用都做了异常兜底，平台能力缺失时返回保守值而不是抛给上层。
/// </summary>
internal static class WindowInterop
{
    /// <summary>
    /// 给窗口加上 WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW，保证显示时不会抢焦点。
    /// 必须在窗口句柄创建之后调用（SourceInitialized）。
    /// </summary>
    public static void ApplyNonActivatingStyles(Window window)
    {
        var handle = GetHandle(window);
        if (handle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var style = NativeMethods.GetWindowLong(handle, NativeMethods.GwlExStyle);
            style |= NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow | NativeMethods.WsExTopmost;
            NativeMethods.SetWindowLong(handle, NativeMethods.GwlExStyle, style);
        }
        catch (Exception)
        {
            // 样式设置失败时窗口仍能工作，只是可能抢焦点；由上层提示用户。
        }
    }

    /// <summary>以"不激活"的方式把窗口置顶。</summary>
    public static void BringToTopWithoutActivation(Window window)
    {
        var handle = GetHandle(window);
        if (handle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            NativeMethods.SetWindowPos(
                handle,
                NativeMethods.HwndTopmost,
                0,
                0,
                0,
                0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow);
        }
        catch (Exception)
        {
            // 忽略：Topmost 属性本身也能保证置顶。
        }
    }

    public static IntPtr GetHandle(Window window)
    {
        if (window is null)
        {
            return IntPtr.Zero;
        }

        return new System.Windows.Interop.WindowInteropHelper(window).Handle;
    }

    public static bool TryGetCursorPosition(out int x, out int y)
    {
        x = 0;
        y = 0;

        try
        {
            if (!NativeMethods.GetCursorPos(out var point))
            {
                return false;
            }

            x = point.X;
            y = point.Y;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>返回光标所在显示器的工作区（物理像素；已排除任务栏）。</summary>
    public static RectD GetWorkingAreaPixels(int x, int y)
    {
        try
        {
            var point = new NativeMethods.POINT { X = x, Y = y };
            var monitor = NativeMethods.MonitorFromPoint(point, NativeMethods.MonitorDefaultToNearest);
            if (monitor != IntPtr.Zero)
            {
                var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
                if (NativeMethods.GetMonitorInfo(monitor, ref info))
                {
                    var work = info.rcWork;
                    return RectD.FromBounds(work.Left, work.Top, work.Right, work.Bottom);
                }
            }
        }
        catch (Exception)
        {
            // 落到下面的兜底值。
        }

        return new RectD(0, 0, 1920, 1080);
    }

    /// <summary>光标所在显示器的缩放比例（1.0 = 100%）。</summary>
    public static double GetScaleFactorAt(int x, int y)
    {
        // Win7 / Win8 没有 shcore.GetDpiForMonitor，先判系统版本再调用，
        // 避免每次取 DPI 都触发一次 DllNotFoundException 的异常开销。
        if (OsCompat.HasShcoreDpi)
        {
            try
            {
                var point = new NativeMethods.POINT { X = x, Y = y };
                var monitor = NativeMethods.MonitorFromPoint(point, NativeMethods.MonitorDefaultToNearest);
                if (monitor != IntPtr.Zero &&
                    NativeMethods.GetDpiForMonitor(monitor, NativeMethods.MdtEffectiveDpi, out var dpiX, out _) == 0 &&
                    dpiX > 0)
                {
                    return dpiX / 96.0;
                }
            }
            catch (Exception)
            {
                // shcore 调用失败时落到下面的 GDI 系统 DPI 回退。
            }
        }

        try
        {
            var hdc = NativeMethods.GetDC(IntPtr.Zero);
            if (hdc != IntPtr.Zero)
            {
                try
                {
                    var dpiX = NativeMethods.GetDeviceCaps(hdc, NativeMethods.LOGPIXELSX);
                    if (dpiX > 0)
                    {
                        return dpiX / 96.0;
                    }
                }
                finally
                {
                    NativeMethods.ReleaseDC(IntPtr.Zero, hdc);
                }
            }
        }
        catch (Exception)
        {
            // 取不到系统 DPI 时按 100% 处理。
        }

        return 1.0;
    }

    public static IntPtr GetForegroundWindow()
    {
        try
        {
            return NativeMethods.GetForegroundWindow();
        }
        catch (Exception)
        {
            return IntPtr.Zero;
        }
    }

    public static bool IsWindow(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return NativeMethods.IsWindow(handle);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static string GetWindowTitle(IntPtr handle)
    {
        if (!IsWindow(handle))
        {
            return string.Empty;
        }

        try
        {
            var buffer = new StringBuilder(512);
            NativeMethods.GetWindowText(handle, buffer, buffer.Capacity);
            return buffer.ToString();
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    /// <summary>窗口属于本进程（手写板、设置窗口、悬浮球、托盘菜单等，不能作为上屏目标）。</summary>
    public static bool IsOwnProcessWindow(IntPtr handle)
    {
        if (!IsWindow(handle))
        {
            return false;
        }

        try
        {
            NativeMethods.GetWindowThreadProcessId(handle, out var processId);
            return processId == NativeMethods.GetCurrentProcessId();
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>窗口类名（如 SunAwtFrame / Chrome_WidgetWin_1），用于识别自绘 / Java AWT 目标。</summary>
    public static string GetWindowClass(IntPtr handle)
    {
        if (!IsWindow(handle))
        {
            return string.Empty;
        }

        try
        {
            var buffer = new StringBuilder(256);
            NativeMethods.GetClassName(handle, buffer, buffer.Capacity);
            return buffer.ToString();
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    /// <summary>任务栏 / 托盘 / 桌面等外壳窗口（点击托盘时前台会短暂变成这些窗口）。</summary>
    public static bool IsShellWindow(IntPtr handle)
    {
        if (!IsWindow(handle))
        {
            return false;
        }

        try
        {
            var buffer = new StringBuilder(64);
            NativeMethods.GetClassName(handle, buffer, buffer.Capacity);
            var className = buffer.ToString();
            return className is "Shell_TrayWnd"
                or "Shell_SecondaryTrayWnd"
                or "NotifyIconOverflowWindow"
                or "TopLevelWindowForOverflowXamlIsland"
                or "Progman"
                or "WorkerW";
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>目标窗口是否以管理员权限运行（用于判断 SendInput 是否会被 UIPI 拦截）。</summary>
    public static bool IsProcessElevated(IntPtr windowHandle)
    {
        if (!IsWindow(windowHandle))
        {
            return false;
        }

        try
        {
            NativeMethods.GetWindowThreadProcessId(windowHandle, out var processId);
            if (processId == 0)
            {
                return false;
            }

            var process = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, processId);
            if (process == IntPtr.Zero)
            {
                // 打不开通常意味着权限更高（例如系统进程），保守认为已提权。
                return true;
            }

            try
            {
                return IsTokenElevated(process);
            }
            finally
            {
                NativeMethods.CloseHandle(process);
            }
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static bool IsCurrentProcessElevated()
    {
        try
        {
            return IsTokenElevated(NativeMethods.GetCurrentProcess());
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsTokenElevated(IntPtr process)
    {
        if (!NativeMethods.OpenProcessToken(process, NativeMethods.TokenQuery, out var token))
        {
            return false;
        }

        try
        {
            var elevation = new NativeMethods.TOKEN_ELEVATION();
            var size = Marshal.SizeOf<NativeMethods.TOKEN_ELEVATION>();
            if (!NativeMethods.GetTokenInformation(token, NativeMethods.TokenElevationClass, ref elevation, size, out _))
            {
                return false;
            }

            return elevation.TokenIsElevated != 0;
        }
        finally
        {
            NativeMethods.CloseHandle(token);
        }
    }
}
