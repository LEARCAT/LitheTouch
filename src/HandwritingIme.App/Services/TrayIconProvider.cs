using System.Drawing;
using System.IO;
using System.Reflection;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Services;

/// <summary>
/// 托盘图标加载器：只产出 <see cref="Icon"/>，完全不接触 WPF 的 ImageSource。
///
/// 根因：H.NotifyIcon 的 <c>IconSource</c> 会走 ImageExtensions.ToStreamAsync 的 URI 分支，
/// 对非 BitmapSource（以及部分冻结帧）直接 <c>new Uri(imageSource.ToString())</c>，
/// 于是抛 UriFormatException，托盘空白。改用 <c>TaskbarIcon.Icon</c>（原生 HICON）后
/// 这条路径完全不存在，Windows 只认 GDI 句柄。
/// </summary>
internal static class TrayIconProvider
{
    public const string ResourceName = "HandwritingIme.Assets.app.ico";

    /// <summary>
    /// 按配色读取内嵌的多尺寸 ICO，按目标像素尺寸挑一帧并构造 <see cref="Icon"/>。
    /// 任何失败都返回 null + 原因，绝不抛出：调用方据此静默跳过托盘。
    /// </summary>
    public static Icon? TryLoad(int preferredSize, out string? error, IconTone tone = IconTone.Blue,
        FloatingBallIcon iconStyle = FloatingBallIcon.FountainPen)
    {
        error = null;

        try
        {
            // 按当前配色与图案读取托盘 ICO；新资源缺失时回退到旧 app.ico（保证托盘不空白）。
            var bytes = IconThemeService.TryReadTrayBytes(tone, iconStyle) ?? ReadEmbeddedBytes();
            if (bytes is null)
            {
                error = $"内嵌托盘图标资源不存在（{tone}）";
                ErrorLog.AppendLine(error);
                return null;
            }

            if (!IcoFile.TryParse(bytes, out var frames, out var parseError))
            {
                error = $"app.ico 解析失败：{parseError}";
                ErrorLog.AppendLine(error);
                return null;
            }

            var frame = IcoFile.SelectFrame(frames, preferredSize);
            if (frame is null)
            {
                error = "app.ico 里没有任何可用帧";
                ErrorLog.AppendLine(error);
                return null;
            }

            var icon = CreateIcon(bytes, frame);

            // 便于远程确认“发布包里的 ico 到底带了哪些尺寸”。
            ErrorLog.AppendLine($"托盘图标已加载：{frame.DisplaySize}（可用帧 {IcoFile.Describe(frames)}）");
            return icon;
        }
        catch (Exception ex)
        {
            error = $"加载托盘图标失败：{ex.Message}";
            ErrorLog.AppendException("加载托盘图标失败", ex);
            return null;
        }
    }

    private static Icon? CreateIcon(byte[] bytes, IcoFrame frame)
    {
        try
        {
            // 按帧尺寸构造：System.Drawing.Icon 会从同一份 ICO 里选中对应帧（含 PNG 帧）。
            return new Icon(new MemoryStream(bytes, writable: false), new Size(frame.Width, frame.Height));
        }
        catch (Exception ex)
        {
            // 极少数系统上带 PNG 帧的 ICO 在按尺寸选择时会失败，退化为默认帧再试一次。
            ErrorLog.AppendException($"按 {frame.DisplaySize} 构造托盘图标失败，尝试默认帧", ex);
            return new Icon(new MemoryStream(bytes, writable: false));
        }
    }

    private static byte[]? ReadEmbeddedBytes()
    {
        using var stream = typeof(TrayIconProvider).GetTypeInfo().Assembly.GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            return null;
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
