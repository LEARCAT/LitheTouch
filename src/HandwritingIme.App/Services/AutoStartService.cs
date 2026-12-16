using Microsoft.Win32;

namespace HandwritingIme.App.Services;

/// <summary>
/// 开机启动开关：写入当前用户的 HKCU\...\Run 注册表项，登录后由 Explorer 自动拉起。
/// 只写当前用户（不需要管理员权限），值为当前 exe 的完整路径并用引号包裹，
/// 兼容含空格的安装目录（默认 D:\LitheTouch）。
/// </summary>
public static class AutoStartService
{
    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "LitheTouch";

    /// <summary>按开关同步注册表。返回是否成功；失败时静默返回 false，不影响设置保存。</summary>
    public static bool Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                return false;
            }

            if (!enabled)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                return true;
            }

            var exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                exePath = System.IO.Path.Combine(
                    System.AppContext.BaseDirectory, "LitheTouch.exe");
            }

            key.SetValue(ValueName, $"\"{exePath}\"", RegistryValueKind.String);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>读取当前是否已经设置开机启动。</summary>
    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is not null;
        }
        catch
        {
            return false;
        }
    }
}
