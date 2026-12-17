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

            // 优先用交付给用户的品牌 exe（LitheTouch.exe），而不是进程主模块名
            // （内部程序集名是 HandwritingIme.exe，用它做自启会让用户看到两个入口）。
            var brandedExe = System.IO.Path.Combine(
                System.AppContext.BaseDirectory, "LitheTouch.exe");
            var exePath = System.IO.File.Exists(brandedExe)
                ? brandedExe
                : System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                exePath = brandedExe;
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

    /// <summary>
    /// 现有 Run 项是否指向有效的品牌 exe（带引号的完整路径）。
    /// 旧版本可能写入无引号路径或内部程序集名，这里识别出来以便启动时自动纠正。
    /// </summary>
    public static bool IsConfiguredCorrectly()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var raw = key?.GetValue(ValueName) as string;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            var expected = System.IO.Path.Combine(
                System.AppContext.BaseDirectory, "LitheTouch.exe");
            // 必须是带引号的完整路径（兼容含空格目录），且指向当前品牌 exe。
            var trimmed = raw.Trim();
            if (!trimmed.StartsWith("\"") || !trimmed.EndsWith("\""))
            {
                return false;
            }
            var unquoted = trimmed.Trim('"');
            return System.IO.Path.GetFullPath(unquoted)
                       .Equals(System.IO.Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase)
                   && System.IO.File.Exists(unquoted);
        }
        catch
        {
            return false;
        }
    }
}
