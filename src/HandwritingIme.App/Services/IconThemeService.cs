using System.IO;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HandwritingIme.Core.Models;

namespace HandwritingIme.App.Services;

/// <summary>
/// 悬浮球 / 托盘图标配色的统一映射：一处定义 tone → 资源名，两处共用，
/// 保证「切换配色时悬浮球和托盘同步更新」。
///
/// 悬浮球使用 WPF Image 资源（pack URI），托盘使用内嵌的多尺寸 ICO（原生 HICON），
/// 两条路径都由 <see cref="IconTone"/> 驱动，避免各写一套 switch 后不同步。
/// </summary>
internal static class IconThemeService
{
    /// <summary>
    /// 悬浮球 PNG 的 pack URI（相对程序集根）。
    /// 图案由 <paramref name="icon"/> 决定：钢笔（默认，白色钢笔笔尖与笔迹）与
    /// 手写笔（原默认白色笔剪影）各为独立的 PNG 系列，共用同一套 IconTone 配色；
    /// 外形（圆 / 圆角方）仍由窗口裁剪实现。
    /// </summary>
    public static string FloatingResourcePath(IconTone tone, FloatingBallShape shape = FloatingBallShape.Round,
        FloatingBallIcon icon = FloatingBallIcon.FountainPen)
    {
        var suffix = icon switch
        {
            FloatingBallIcon.FountainPen => "-fountainpen",
            _ => (shape == FloatingBallShape.Square ? "-square" : string.Empty),
        };
        return $"Assets/icons/{FileName(tone)}-floating{suffix}.png";
    }

    /// <summary>
    /// 托盘 ICO 的内嵌资源逻辑名：钢笔（默认）用钢笔托盘，
    /// 选「手写笔」时回到原手写笔托盘 ICO；配色仍由 <paramref name="tone"/> 统一驱动。
    /// </summary>
    public static string TrayResourceName(IconTone tone, FloatingBallIcon icon = FloatingBallIcon.FountainPen)
        => icon == FloatingBallIcon.Pen
            ? $"HandwritingIme.Assets.icons.{FileName(tone)}-tray.ico"
            : $"HandwritingIme.Assets.icons.{FileName(tone)}-fountainpen-tray.ico";

    /// <summary>创建悬浮球用的 ImageSource；失败返回 null，由调用方保留原图标。</summary>
    /// <summary>创建悬浮球用 ImageSource；displayPixels 为目标物理像素，按它解码避免放大锯齿。</summary>
    public static ImageSource? TryCreateFloatingImage(IconTone tone, FloatingBallShape shape = FloatingBallShape.Round,
        FloatingBallIcon icon = FloatingBallIcon.FountainPen, int displayPixels = 0)
    {
        try
        {
            var uri = new Uri($"pack://application:,,,/{FloatingResourcePath(tone, shape, icon)}", UriKind.Absolute);
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = uri;
            image.CacheOption = BitmapCacheOption.OnLoad;
            // 悬浮球源图 256px：按目标物理像素解码，但绝不放大超过原生分辨率。
            if (displayPixels > 0)
            {
                image.DecodePixelWidth = Math.Min(displayPixels, 256);
            }
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            ErrorLog.AppendException($"加载悬浮球图标失败（{tone}/{shape}/{icon}）", ex);
            return null;
        }
    }

    /// <summary>读取托盘 ICO 的字节；失败返回 null。</summary>
    public static byte[]? TryReadTrayBytes(IconTone tone, FloatingBallIcon icon = FloatingBallIcon.FountainPen)
    {
        var name = TrayResourceName(tone, icon);
        using var stream = typeof(IconThemeService).GetTypeInfo().Assembly.GetManifestResourceStream(name);
        if (stream is null)
        {
            ErrorLog.AppendLine($"托盘图标资源不存在：{name}");
            return null;
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static string FileName(IconTone tone) => tone switch
    {
        // 文件名沿用轻格分窗主题色键名，和 tools/generate-app-icons.py 的 TONES 一致。
        IconTone.Blue => "tone-blue",
        IconTone.Mint => "tone-green",
        IconTone.Orange => "tone-orange",
        IconTone.Violet => "tone-purple",
        IconTone.Gray => "tone-slate",
        IconTone.Crimson => "tone-red",
        IconTone.Pink => "tone-rose",
        IconTone.Cyan => "tone-cyan",
        IconTone.Gold => "tone-amber",
        IconTone.InkBlue => "tone-indigo",
        IconTone.DarkGreen => "tone-pine",
        IconTone.Default => "tone-default",
        _ => "tone-default",
    };
}
