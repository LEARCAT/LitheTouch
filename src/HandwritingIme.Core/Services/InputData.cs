using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace HandwritingIme.Core.Services;

/// <summary>读取随 Core 程序集一起打包的数据文件（Data/**，部分为 gzip）。</summary>
internal static class InputData
{
    private const string Prefix = "HandwritingIme.Core.Data.";

    public static Stream Open(string relativePath)
    {
        var name = Prefix + relativePath.Replace('/', '.').Replace('\\', '.');
        var stream = typeof(InputData).Assembly.GetManifestResourceStream(name);
        if (stream is null)
        {
            throw new FileNotFoundException($"找不到内嵌数据 {name}，请确认 Data 目录已作为 EmbeddedResource 打包。");
        }

        return relativePath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            ? new GZipStream(stream, CompressionMode.Decompress)
            : stream;
    }

    public static StreamReader OpenText(string relativePath)
        => new(Open(relativePath), Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 65536);
}
