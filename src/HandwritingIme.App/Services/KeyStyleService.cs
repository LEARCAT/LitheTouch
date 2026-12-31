using System.Windows;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Services;

/// <summary>
/// 按键皮肤切换：替换 Application.Resources 中 KeyStyles 路径下的资源字典。
/// 模板里所有造型属性都以 DynamicResource 引用 Skin*，因此换字典后所有键帽即时更新，
/// 且皮肤字典使用独立的 Skin* 资源名，不会覆盖明暗主题字典里的画刷。
/// </summary>
public static class KeyStyleService
{
    // 最近一次成功应用的皮肤文件名：相同皮肤重复应用没有意义，还会让全窗口
    // DynamicResource 失效重绘（调整面板尺寸等实时预览时每次滑块刻度都触发一次）。
    private static string? _lastAppliedFile;

    /// <summary>应用按键皮肤；成功返回 true。失败时保留当前皮肤（最差也有 App.xaml 里的经典实体）。</summary>
    public static bool Apply(KeyStyle style)
    {
        try
        {
            var fileName = style switch
            {
                KeyStyle.Ios => "Ios.xaml",
                KeyStyle.Flat => "Flat.xaml",
                KeyStyle.Raised => "Raised.xaml",
                KeyStyle.Mechanical => "Mechanical.xaml",
                KeyStyle.VintageTypewriter => "VintageTypewriter.xaml",
                KeyStyle.DarkGray => "DarkGray.xaml",
                KeyStyle.ColorfulLight => "ColorfulLight.xaml",
                KeyStyle.SlateFunction => "SlateFunction.xaml",
                KeyStyle.BaiduWhite => "BaiduWhite.xaml",
                KeyStyle.CreamNine => "CreamNine.xaml",
                KeyStyle.LotusPink => "LotusPink.xaml",
                _ => "Classic.xaml",
            };
            if (fileName == _lastAppliedFile && HasAppliedDictionary(fileName))
            {
                return true;
            }

            if (!TryApply(fileName))
            {
                return false;
            }

            _lastAppliedFile = fileName;
            return true;
        }
        catch (Exception ex)
        {
            ErrorLog.AppendException($"加载按键皮肤失败（{style}）", ex);
            return false;
        }
    }

    private static bool HasAppliedDictionary(string fileName)
    {
        var app = Application.Current;
        if (app is null)
        {
            return false;
        }

        var suffix = $"Views/Themes/KeyStyles/{fileName}";
        foreach (var item in app.Resources.MergedDictionaries)
        {
            var source = item.Source?.OriginalString;
            if (source is not null && source.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryApply(string fileName)
    {
        var app = Application.Current;
        if (app is null)
        {
            return false;
        }

        var uri = new Uri(
            $"pack://application:,,,/HandwritingIme;component/Views/Themes/KeyStyles/{fileName}",
            UriKind.Absolute);
        var dictionary = new ResourceDictionary { Source = uri };

        // 冻结贴图类画刷：ImageBrush 的 ImageSource 冻结后可跨线程安全共享，
        // WPF 每帧渲染无需对可冻结对象做克隆/变更检测，降低按键动画期间的开销。
        // 只冻结 ImageBrush（键帽贴图），不碰 SolidColorBrush 等可能被动态改色的资源。
        foreach (var value in dictionary.Values)
        {
            if (value is System.Windows.Media.ImageBrush brush && brush.CanFreeze)
            {
                brush.Freeze();
            }
        }

        // 先加后删：即使新字典加载失败，也不会出现 Skin* 资源整体缺失的空窗。
        var merged = app.Resources.MergedDictionaries;
        var stale = new List<ResourceDictionary>();
        foreach (var item in merged)
        {
            var source = item.Source?.OriginalString;
            if (ResourceDictionaryPaths.IsKeyStyle(source))
            {
                stale.Add(item);
            }
        }

        merged.Add(dictionary);
        foreach (var item in stale)
        {
            merged.Remove(item);
        }

        return true;
    }
}
