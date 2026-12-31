using System.Windows;
using System.Windows.Media;
using HandwritingIme.Core.Models;

namespace HandwritingIme.App.Services;

/// <summary>
/// 强调色跟随图标配色：把 IconTone 的主色写到 Application.Resources 顶层，
/// 覆盖主题字典（Light/Dark）里的 AccentBrush 以及按键皮肤字典里的 SkinKeyPress。
/// 顶层直接资源的查找优先级高于 MergedDictionaries，因此无论主题 / 皮肤如何切换，
/// DynamicResource 引用都会解析到这里的图标主色，实现轻格分窗 11 种主题色联动。
/// </summary>
public static class AccentColorService
{
    // 与 tools/generate-app-icons.py 的 TONES 保持一致（图标主色）。
    private static readonly IReadOnlyDictionary<IconTone, Color> ToneColors =
        new Dictionary<IconTone, Color>
        {
            // 轻格分窗 LitheZones 的 11 种主题强调色（share/panel.py ACCENTS）。
            [IconTone.Blue] = Color.FromRgb(0x2D, 0x7F, 0xF9), // 蔚蓝
            [IconTone.Mint] = Color.FromRgb(0x00, 0xA8, 0x70), // 青绿
            [IconTone.Violet] = Color.FromRgb(0x8E, 0x5C, 0xF7), // 紫罗兰
            [IconTone.Orange] = Color.FromRgb(0xF5, 0xA6, 0x23), // 暖橙
            [IconTone.Crimson] = Color.FromRgb(0xE5, 0x45, 0x45), // 朱红
            [IconTone.Cyan] = Color.FromRgb(0x00, 0xA0, 0xB0), // 青蓝
            [IconTone.InkBlue] = Color.FromRgb(0x44, 0x57, 0xC9), // 靛青
            [IconTone.DarkGreen] = Color.FromRgb(0x2E, 0x7D, 0x5B), // 松绿
            [IconTone.Pink] = Color.FromRgb(0xD8, 0x1B, 0x60), // 玫红
            [IconTone.Gold] = Color.FromRgb(0xB7, 0x79, 0x1F), // 琥珀
            [IconTone.Gray] = Color.FromRgb(0x5B, 0x65, 0x73), // 石墨
            [IconTone.InkBlack] = Color.FromRgb(0x2F, 0x35, 0x3C), // 墨黑
            [IconTone.Default] = Color.FromRgb(0x00, 0x31, 0x53), // 默认：普鲁士蓝 #003153
        };

    // 最近一次应用的配色：重复写入 SolidColorBrush 会触发所有引用 AccentBrush / SkinKeyPress
    // 的控件重绘，拖动尺寸滑块等实时预览里没有必要每刻度重建一次。
    private static IconTone? _lastTone;

    /// <summary>让强调色与按键按下色跟随图标主色；失败时保留主题默认色，不抛异常。</summary>
    public static void Apply(IconTone tone)
    {
        try
        {
            var app = Application.Current;
            if (app is null)
            {
                return;
            }

            if (_lastTone == tone
                && app.Resources["AccentBrush"] is SolidColorBrush accent
                && accent.Color == ToneColors.GetValueOrDefault(tone, ToneColors[IconTone.Default]))
            {
                return;
            }

            if (!ToneColors.TryGetValue(tone, out var color))
            {
                color = ToneColors[IconTone.Default];
            }

            app.Resources["AccentBrush"] = new SolidColorBrush(color);
            app.Resources["SkinKeyPress"] = new SolidColorBrush(color);
            _lastTone = tone;
        }
        catch (Exception ex)
        {
            ErrorLog.AppendException($"应用图标强调色失败（{tone}）", ex);
        }
    }
}
