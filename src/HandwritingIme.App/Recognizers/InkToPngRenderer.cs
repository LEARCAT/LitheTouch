using System.IO;
using System.IO.Compression;
using System.Text;
using HandwritingIme.Core.Models;

namespace HandwritingIme.App.Recognizers;

/// <summary>
/// 把笔迹渲染成固定尺寸白底二值 PNG，供 PaddleOCR rec-only 识别。
///
/// 资料里的坑点：笔迹粗细、画布背景、图片分辨率会明显影响识别率，
/// 所以这里统一预处理：白底、黑线、固定输出尺寸、按笔迹包围盒等比缩放并留白边。
/// 纯 managed 实现（自带 PNG 编码），不引入 System.Drawing 原生依赖，
/// 保证自包含单文件 exe 不需要额外原生库。
/// </summary>
internal static class InkToPngRenderer
{
    /// <summary>
    /// 渲染笔迹为 PNG 字节。
    /// </summary>
    /// <param name="strokes">笔迹集合。</param>
    /// <param name="width">输出宽（像素）。</param>
    /// <param name="height">输出高（像素）。</param>
    /// <param name="strokeThickness">线宽（像素），资料建议固定线宽。</param>
    public static byte[] Render(
        IReadOnlyList<InkStroke> strokes,
        int width = 320,
        int height = 96,
        int strokeThickness = 3)
    {
        // 白底灰度缓冲：0 = 黑（笔迹），255 = 白（背景）。
        var pixels = new byte[width * height];
        NmCompat.Fill(pixels, (byte)255);

        var points = strokes.Where(s => !s.IsEmpty).SelectMany(s => s.Points).ToArray();
        if (points.Length == 0)
        {
            return EncodePng(pixels, width, height);
        }

        var minX = points.Min(p => p.X);
        var maxX = points.Max(p => p.X);
        var minY = points.Min(p => p.Y);
        var maxY = points.Max(p => p.Y);

        var inkW = Math.Max(1, maxX - minX);
        var inkH = Math.Max(1, maxY - minY);

        // 留白边：四周各 8% 的识别区域，避免笔画贴边被裁。
        var marginX = width * 0.08;
        var marginY = height * 0.08;
        var usableW = Math.Max(1, width - marginX * 2);
        var usableH = Math.Max(1, height - marginY * 2);

        var scale = Math.Min(usableW / inkW, usableH / inkH);
        // 中文单字通常近方形：等比缩放后居中，避免字形被拉扁。
        var offsetX = marginX + (usableW - inkW * scale) / 2;
        var offsetY = marginY + (usableH - inkH * scale) / 2;

        foreach (var stroke in strokes)
        {
            if (stroke.IsEmpty || stroke.Points.Count == 0)
            {
                continue;
            }

            for (var i = 1; i < stroke.Points.Count; i++)
            {
                var a = stroke.Points[i - 1];
                var b = stroke.Points[i];
                var x0 = (int)Math.Round(offsetX + (a.X - minX) * scale);
                var y0 = (int)Math.Round(offsetY + (a.Y - minY) * scale);
                var x1 = (int)Math.Round(offsetX + (b.X - minX) * scale);
                var y1 = (int)Math.Round(offsetY + (b.Y - minY) * scale);
                DrawDiscLine(pixels, width, height, x0, y0, x1, y1, strokeThickness);
            }

            // 单点笔画（轻点）：画一个圆点，避免整笔丢失。
            if (stroke.Points.Count == 1)
            {
                var p = stroke.Points[0];
                var x = (int)Math.Round(offsetX + (p.X - minX) * scale);
                var y = (int)Math.Round(offsetY + (p.Y - minY) * scale);
                DrawDisc(pixels, width, height, x, y, strokeThickness);
            }
        }

        return EncodePng(pixels, width, height);
    }

    /// <summary>带圆头的线段：沿线插值，每点画一个圆盘，保证线宽均匀、无锯齿断点。</summary>
    private static void DrawDiscLine(
        byte[] pixels, int width, int height,
        int x0, int y0, int x1, int y1, int strokeThickness)
    {
        var dx = x1 - x0;
        var dy = y1 - y0;
        var steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
        if (steps == 0)
        {
            DrawDisc(pixels, width, height, x0, y0, strokeThickness);
            return;
        }

        for (var i = 0; i <= steps; i++)
        {
            var t = (double)i / steps;
            var x = (int)Math.Round(x0 + dx * t);
            var y = (int)Math.Round(y0 + dy * t);
            DrawDisc(pixels, width, height, x, y, strokeThickness);
        }
    }

    private static void DrawDisc(byte[] pixels, int width, int height, int cx, int cy, int strokeThickness)
    {
        var r = Math.Max(0, (strokeThickness - 1) / 2);
        var r2 = r * r;
        for (var y = cy - r; y <= cy + r; y++)
        {
            if (y < 0 || y >= height)
            {
                continue;
            }

            for (var x = cx - r; x <= cx + r; x++)
            {
                if (x < 0 || x >= width)
                {
                    continue;
                }

                var ddx = x - cx;
                var ddy = y - cy;
                if (ddx * ddx + ddy * ddy <= r2)
                {
                    pixels[y * width + x] = 0;
                }
            }
        }
    }

    /// <summary>极简灰度 PNG 编码器（8-bit，非隔行），纯 managed。</summary>
    private static byte[] EncodePng(byte[] gray, int width, int height)
    {
        using var ms = new MemoryStream();
        WriteSignature(ms);
        WriteChunk(ms, "IHDR", BuildIhdr(width, height, colorType: 0, bitDepth: 8));
        WriteChunk(ms, "IDAT", DeflateRaw(BuildScanlines(gray, width, height)));
        WriteChunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static void WriteSignature(Stream s)
        => s.WriteBytes(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A });

    private static byte[] BuildIhdr(int width, int height, byte colorType, byte bitDepth)
    {
        using var ms = new MemoryStream();
        WriteBigEndian(ms, width);
        WriteBigEndian(ms, height);
        ms.WriteByte(bitDepth);
        ms.WriteByte(colorType);   // 0 = 灰度
        ms.WriteByte(0);           // 压缩
        ms.WriteByte(0);           // 过滤
        ms.WriteByte(0);           // 非隔行
        return ms.ToArray();
    }

    private static byte[] BuildScanlines(byte[] gray, int width, int height)
    {
        var stride = width; // 8-bit 灰度，每像素 1 字节
        var raw = new byte[(stride + 1) * height];
        for (var y = 0; y < height; y++)
        {
            var rowStart = y * (stride + 1);
            raw[rowStart] = 0; // filter type: None
            Buffer.BlockCopy(gray, y * width, raw, rowStart + 1, width);
        }

        return raw;
    }

    private static byte[] DeflateRaw(byte[] data)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(data, 0, data.Length);
        }

        return output.ToArray();
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        WriteBigEndian(s, data.Length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes, 0, typeBytes.Length);
        s.Write(data, 0, data.Length);

        // CRC32（PNG 用标准 CRC-32）
        var crcInput = new byte[typeBytes.Length + data.Length];
        Buffer.BlockCopy(typeBytes, 0, crcInput, 0, typeBytes.Length);
        Buffer.BlockCopy(data, 0, crcInput, typeBytes.Length, data.Length);
        WriteBigEndian(s, (int)Crc32(crcInput));
    }

    private static void WriteBigEndian(Stream s, int value)
    {
        s.WriteByte((byte)(value >> 24));
        s.WriteByte((byte)(value >> 16));
        s.WriteByte((byte)(value >> 8));
        s.WriteByte((byte)value);
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }
}
