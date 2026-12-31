using System.Windows;
using System.Windows.Media;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Services;

/// <summary>
/// 浅色/深色主题切换：替换 Application.Resources 中的主题字典。
/// 资源缺失 / XAML 解析失败时保留当前主题并返回 false，绝不把异常抛到启动链路。
/// </summary>
public static class ThemeService
{
    // 最近一次成功应用的主题 / 键盘风格：拖动面板宽高滑块等只改尺寸的预览里，
    // 每次刻度都重新加载主题字典会触发全窗口 DynamicResource 失效与重绘（滑块卡顿的主因），
    // 相同组合直接跳过。
    private static ThemeMode? _lastTheme;
    private static KeyStyle? _lastKeyStyle;

    /// <summary>
    /// 应用主题：浅色 / 深色使用对应主题字典；「自动」以外，还按当前键盘风格
    /// 生成一整套匹配的面板配色（底色、前景、候选条、画布、设置控件等），
    /// 而不是简单地在浅色 / 深色两个字典之间切换。
    /// </summary>
    public static bool Apply(ThemeMode theme, KeyStyle keyStyle)
    {
        var app = Application.Current;
        var effective = Resolve(theme, keyStyle);
        try
        {
            var fileName = effective == ThemeMode.Dark ? "Dark.xaml" : "Light.xaml";
            var suffix = $"Views/Themes/{fileName}";
            // 同一个主题字典已在资源里就不再重新解析 XAML：只有「自动」主题下换按键风格
            // 或显式切明暗时才需要替换字典 / 重写顶层配色。
            var reloaded = false;
            if (!HasAppliedDictionary(app, suffix))
            {
                if (!TryApply(fileName))
                {
                    return false;
                }

                reloaded = true;
            }

            if (reloaded || _lastTheme != theme || _lastKeyStyle != keyStyle)
            {
                ApplyAutoPalette(theme == ThemeMode.Auto ? keyStyle : null);
                _lastTheme = theme;
                _lastKeyStyle = keyStyle;
            }

            return true;
        }
        catch (Exception ex)
        {
            ErrorLog.AppendException($"加载{(effective == ThemeMode.Dark ? "深色" : "浅色")}主题失败", ex);
            return false;
        }
    }

    private static bool HasAppliedDictionary(Application? app, string suffix)
    {
        if (app is null)
        {
            return false;
        }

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

    /// <summary>
    /// 把自动主题的配色写到 Application.Resources 顶层，优先于所有主题字典；
    /// 只覆盖面板级画刷，键帽颜色仍由当前键盘皮肤决定。显式主题时清空这些覆盖。
    /// </summary>
    private static void ApplyAutoPalette(KeyStyle? keyStyle)
    {
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        foreach (var key in AutoThemePalette.ResourceKeys)
        {
            app.Resources.Remove(key);
        }

        if (keyStyle is null)
        {
            return;
        }

        var palette = AutoThemePalette.For(keyStyle.Value);
        foreach (var brush in palette.Brushes)
        {
            app.Resources[brush.Key] = new SolidColorBrush(ParseHex(brush.Value));
        }
    }

    private static Color ParseHex(string hex)
    {
        // 需要纯 WPF 颜色值，但不要依赖 CurrentCulture 的 ColorConverter。
        var rgb = Convert.ToInt32(hex.TrimStart('#'), 16);
        return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    /// <summary>把「自动」主题解析为实际的 Light / Dark；显式选择保持不变。</summary>
    public static ThemeMode Resolve(ThemeMode theme, KeyStyle keyStyle)
        => ThemeResolver.Resolve(theme, keyStyle);

    private static bool TryApply(string fileName)
    {
        var app = Application.Current;
        if (app is null)
        {
            return false;
        }

        var uri = new Uri($"pack://application:,,,/HandwritingIme;component/Views/Themes/{fileName}", UriKind.Absolute);
        var dictionary = new ResourceDictionary { Source = uri };

        // 只替换 Light/Dark 主题字典，绝不能误删 /Views/Themes/KeyStyles/ 下的按键皮肤字典：
        // 皮肤字典必须排在主题字典之后，才能覆盖 KeyBackground / ModifierKeyBackground 等同名画刷。
        // 之前用 "/Views/Themes/" 前缀匹配会把皮肤一起删掉，导致所有皮肤都退化成默认浅灰键帽。
        var merged = app.Resources.MergedDictionaries;
        var stale = new List<ResourceDictionary>();
        var insertIndex = merged.Count;
        for (var i = 0; i < merged.Count; i++)
        {
            var source = merged[i].Source?.OriginalString;
            if (ResourceDictionaryPaths.IsKeyStyle(source))
            {
                // 主题必须插在第一个皮肤字典之前；只在皮肤之前记录一次位置。
                insertIndex = Math.Min(insertIndex, i);
                continue;
            }

            if (ResourceDictionaryPaths.IsTheme(source))
            {
                stale.Add(merged[i]);
                insertIndex = Math.Min(insertIndex, i);
            }
        }

        // 先插新字典再移除旧字典：即使加载失败，也不会出现“旧主题已删、新主题没进来”的空窗。
        merged.Insert(Math.Min(insertIndex, merged.Count), dictionary);
        foreach (var item in stale)
        {
            merged.Remove(item);
        }

        return true;
    }
}
