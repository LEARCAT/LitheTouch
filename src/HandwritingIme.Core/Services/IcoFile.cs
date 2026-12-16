namespace HandwritingIme.Core.Services;

/// <summary>ICO 目录里的一帧（只描述尺寸与数据位置，不包含像素）。</summary>
public sealed record IcoFrame(int Width, int Height, int BitDepth, int BytesInResource, int Offset)
{
    public string DisplaySize => $"{Width}x{Height}";
}

/// <summary>
/// 最小 ICO 目录解析器，不依赖 System.Drawing / WPF，因此可以在 Linux CI 上单测：
/// <list type="bullet">
/// <item>验证打包进程序集的 app.ico 确实带 16/24/32/48/64/256 多尺寸帧；</item>
/// <item>托盘加载失败时把“文件里到底有哪些帧”写进 error.log，便于远程排查。</item>
/// </list>
/// 只解析 ICONDIR 头，不碰帧数据，所以 PNG 压缩帧也能正确列出尺寸。
/// </summary>
public static class IcoFile
{
    /// <summary>防御性上限：正常图标不会超过几十帧。</summary>
    public const int MaxFrameCount = 64;

    /// <summary>ICONDIR 头长度（reserved / type / count）。</summary>
    public const int HeaderSize = 6;

    /// <summary>单个 ICONDIRENTRY 长度。</summary>
    public const int EntrySize = 16;

    public static bool TryParse(ReadOnlySpan<byte> data, out IReadOnlyList<IcoFrame> frames, out string? error)
    {
        frames = Array.Empty<IcoFrame>();
        error = null;

        if (data.Length < HeaderSize)
        {
            error = $"文件只有 {data.Length} 字节，连 ICONDIR 头都不完整";
            return false;
        }

        var reserved = ReadUInt16(data, 0);
        var type = ReadUInt16(data, 2);
        var count = ReadUInt16(data, 4);

        if (reserved != 0)
        {
            error = $"ICONDIR.reserved 应为 0，实际为 {reserved}";
            return false;
        }

        if (type != 1)
        {
            // type 2 是 CUR（光标），这里只接受图标。
            error = $"ICONDIR.type 应为 1（ICON），实际为 {type}";
            return false;
        }

        if (count == 0 || count > MaxFrameCount)
        {
            error = $"ICONDIR.count 超出范围：{count}";
            return false;
        }

        var required = HeaderSize + (count * EntrySize);
        if (data.Length < required)
        {
            error = $"目录声明 {count} 帧，需要 {required} 字节，实际只有 {data.Length} 字节";
            return false;
        }

        var result = new List<IcoFrame>(count);
        for (var index = 0; index < count; index++)
        {
            var entry = HeaderSize + (index * EntrySize);
            var width = data[entry] == 0 ? 256 : data[entry];
            var height = data[entry + 1] == 0 ? 256 : data[entry + 1];
            var bitDepth = ReadUInt16(data, entry + 6);
            var bytesInResource = (int)ReadUInt32(data, entry + 8);
            var offset = (int)ReadUInt32(data, entry + 12);

            if (bytesInResource <= 0)
            {
                error = $"第 {index} 帧（{width}x{height}）的数据长度为 0";
                return false;
            }

            if (offset < 0 || offset > data.Length || bytesInResource > data.Length - offset)
            {
                error = $"第 {index} 帧（{width}x{height}）越界：offset={offset}, size={bytesInResource}, file={data.Length}";
                return false;
            }

            result.Add(new IcoFrame(width, height, bitDepth, bytesInResource, offset));
        }

        frames = result;
        return true;
    }

    /// <summary>
    /// 按想要的像素尺寸挑帧：精确命中优先，其次取不小于目标的最小帧，再其次取最大帧。
    /// 与 System.Drawing.Icon(stream, size) 的选择规则一致，方便日志与单测对照。
    /// </summary>
    public static IcoFrame? SelectFrame(IReadOnlyList<IcoFrame> frames, int preferredSize)
    {
        NmCompat.ThrowIfNull(frames);

        if (frames.Count == 0)
        {
            return null;
        }

        IcoFrame? bestAbove = null;
        IcoFrame? largest = frames[0];

        foreach (var frame in frames)
        {
            if (frame.Width == preferredSize && frame.Height == preferredSize)
            {
                return frame;
            }

            if (frame.Width >= preferredSize && (bestAbove is null || frame.Width < bestAbove.Width))
            {
                bestAbove = frame;
            }

            if (frame.Width > largest.Width)
            {
                largest = frame;
            }
        }

        return bestAbove ?? largest;
    }

    /// <summary>把帧尺寸拼成一行（error.log 用）：16x16, 24x24, ...</summary>
    public static string Describe(IReadOnlyList<IcoFrame> frames)
    {
        NmCompat.ThrowIfNull(frames);

        return frames.Count == 0
            ? "(无帧)"
            : string.Join(", ", frames.Select(frame => frame.DisplaySize));
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, int offset)
        => (ushort)(data[offset] | (data[offset + 1] << 8));

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset)
        => (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));
}
