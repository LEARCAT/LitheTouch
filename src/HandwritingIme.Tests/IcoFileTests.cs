using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

/// <summary>
/// 托盘图标资源与 ICO 目录解析。
/// 这里不碰 System.Drawing（Linux CI 不支持），只验证真正会出问题的部分：
/// 打包的 app.ico 是否含多尺寸帧、目录损坏时能否安全失败。
/// </summary>
public class IcoFileTests
{
    private const string EmbeddedIconName = "HandwritingIme.Tests.app.ico";

    [Fact]
    public void EmbeddedTrayIcon_ContainsAllRequiredFrameSizes()
    {
        var bytes = ReadEmbeddedIcon();

        var parsed = IcoFile.TryParse(bytes, out var frames, out var error);

        Assert.True(parsed, error);
        var sizes = frames.Select(frame => frame.Width).ToArray();
        foreach (var expected in new[] { 16, 24, 32, 48, 64, 256 })
        {
            Assert.Contains(expected, sizes);
        }

        // 每一帧都必须是正方形且数据在文件范围内。
        Assert.All(frames, frame =>
        {
            Assert.Equal(frame.Width, frame.Height);
            Assert.True(frame.BytesInResource > 0);
            Assert.InRange(frame.Offset + frame.BytesInResource, 0, bytes.Length);
        });
    }

    [Fact]
    public void SelectFrame_PrefersExactThenNextSizeThenLargest()
    {
        var bytes = ReadEmbeddedIcon();
        Assert.True(IcoFile.TryParse(bytes, out var frames, out _));

        Assert.Equal(16, IcoFile.SelectFrame(frames, 16)!.Width);
        Assert.Equal(24, IcoFile.SelectFrame(frames, 20)!.Width);
        Assert.Equal(32, IcoFile.SelectFrame(frames, 32)!.Width);
        Assert.Equal(48, IcoFile.SelectFrame(frames, 40)!.Width);
        Assert.Equal(256, IcoFile.SelectFrame(frames, 512)!.Width);
    }

    [Fact]
    public void TryParse_ReadsSyntheticDirectory()
    {
        var bytes = BuildSyntheticIcon(16, 32, 256);

        var parsed = IcoFile.TryParse(bytes, out var frames, out var error);

        Assert.True(parsed, error);
        Assert.Equal(new[] { 16, 32, 256 }, frames.Select(frame => frame.Width).ToArray());
        Assert.Equal("16x16, 32x32, 256x256", IcoFile.Describe(frames));
    }

    [Fact]
    public void TryParse_RejectsTruncatedFile()
    {
        var bytes = BuildSyntheticIcon(16, 32);
        // 目录完整，但最后一帧的数据被截掉 1 字节。
        var truncated = bytes.Take(bytes.Length - 1).ToArray();

        Assert.False(IcoFile.TryParse(truncated, out var frames, out var error));
        Assert.Empty(frames);
        Assert.Contains("越界", error);
    }

    [Fact]
    public void TryParse_RejectsCursorOrGarbage()
    {
        var bytes = BuildSyntheticIcon(16);
        // 把 ICONDIR.type 改成 2（CUR），托盘图标必须是 ICON。
        bytes[3] = 0;
        bytes[2] = 2;

        Assert.False(IcoFile.TryParse(bytes, out _, out var error));
        Assert.Contains("type", error);

        Assert.False(IcoFile.TryParse(new byte[] { 0, 0 }, out _, out var shortError));
        Assert.NotNull(shortError);
    }

    private static byte[] ReadEmbeddedIcon()
    {
        using var stream = typeof(IcoFileTests).Assembly.GetManifestResourceStream(EmbeddedIconName);
        Assert.NotNull(stream);

        using var memory = new MemoryStream();
        stream!.CopyTo(memory);
        return memory.ToArray();
    }

    /// <summary>构造只含目录的合法 ICO：每帧共享 1 字节占位数据。</summary>
    private static byte[] BuildSyntheticIcon(params int[] sizes)
    {
        var payloadOffset = IcoFile.HeaderSize + (sizes.Length * IcoFile.EntrySize);
        var bytes = new byte[payloadOffset + 1];
        bytes[0] = 0; // reserved
        bytes[1] = 0;
        bytes[2] = 1; // type = ICON
        bytes[3] = 0;
        bytes[4] = (byte)(sizes.Length & 0xFF);
        bytes[5] = (byte)(sizes.Length >> 8);

        for (var index = 0; index < sizes.Length; index++)
        {
            var size = sizes[index];
            var entry = IcoFile.HeaderSize + (index * IcoFile.EntrySize);
            bytes[entry] = (byte)(size == 256 ? 0 : size);
            bytes[entry + 1] = (byte)(size == 256 ? 0 : size);
            bytes[entry + 2] = 0;
            bytes[entry + 3] = 0;
            bytes[entry + 4] = 1; // planes
            bytes[entry + 5] = 0;
            bytes[entry + 6] = 32; // bit count
            bytes[entry + 7] = 0;
            bytes[entry + 8] = 1; // bytesInResource
            bytes[entry + 9] = 0;
            bytes[entry + 10] = 0;
            bytes[entry + 11] = 0;
            var offset = payloadOffset;
            bytes[entry + 12] = (byte)(offset & 0xFF);
            bytes[entry + 13] = (byte)((offset >> 8) & 0xFF);
            bytes[entry + 14] = (byte)((offset >> 16) & 0xFF);
            bytes[entry + 15] = (byte)((offset >> 24) & 0xFF);
        }

        return bytes;
    }
}
