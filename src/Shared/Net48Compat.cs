// Win7 兼容：把 .NET Core 才有的少量 BCL 静态方法集中到一处，
// 构建时由 Directory.Build.targets 链接进每个 net48 工程，代码里统一调用。
// 这些 API 无法用扩展方法补到原类型上（Environment / Math / ArgumentNullException 是静态类），
// 因此工程源码里已把调用点替换为 NmCompat.*。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

/// <summary>net48 缺失的 BCL 静态 API 兼容层。</summary>
internal static class NmCompat
{
    /// <summary>Environment.ProcessId（.NET 5+）的 net48 等价物。</summary>
    public static int ProcessId => Process.GetCurrentProcess().Id;

    /// <summary>Environment.ProcessPath（.NET 5+）的 net48 等价物。</summary>
    public static string ProcessPath
    {
        get
        {
            try
            {
                return Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }
    }

    /// <summary>
    /// Environment.TickCount64（.NET Core 3+）的 net48 等价物。
    /// Environment.TickCount 是 int，24.8 天回绕；转成 uint 再转 long 可保持单调非负，
    /// 对本项目的"最近一次点击在 1 秒内"这类差值判断完全够用。
    /// </summary>
    private static long _monotonicTicks = -1;

    public static long TickCount64
    {
        get
        {
            var raw = (uint)Environment.TickCount;
            while (true)
            {
                var current = Volatile.Read(ref _monotonicTicks);
                if (current < 0)
                {
                    var initial = (long)raw;
                    if (Interlocked.CompareExchange(ref _monotonicTicks, initial, -1L) == -1L)
                    {
                        return initial;
                    }

                    continue;
                }

                var baseHigh = current & ~0xFFFFFFFFL;
                var high = raw < (uint)current ? baseHigh + (1L << 32) : baseHigh;
                var next = high | raw;
                if (next <= current)
                {
                    return current;
                }

                if (Interlocked.CompareExchange(ref _monotonicTicks, next, current) == current)
                {
                    return next;
                }
            }
        }
    }

    /// <summary>ArgumentNullException.ThrowIfNull（.NET 6+）的 net48 等价物。</summary>
    public static void ThrowIfNull(
        object? argument,
        [CallerArgumentExpression(nameof(argument))] string? paramName = null)
    {
        if (argument is null)
        {
            throw new ArgumentNullException(paramName);
        }
    }

    /// <summary>Math.Clamp（.NET Core 2+）的 net48 等价物。</summary>
    public static T Clamp<T>(T value, T min, T max) where T : IComparable<T>
    {
        if (value.CompareTo(min) < 0)
        {
            return min;
        }

        if (value.CompareTo(max) > 0)
        {
            return max;
        }

        return value;
    }

    // ---- 其余 .NET Core → net48 缺失 API ----

    public static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    public static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';

    public static bool IsAsciiLetterOrDigit(char c)
        => c is >= '0' and <= '9' or >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    public static bool IsDefined<T>(T value) where T : struct, Enum
        => Enum.IsDefined(typeof(T), value);

    public static T[] GetValues<T>() where T : struct, Enum
        => (T[])Enum.GetValues(typeof(T));

    public static byte[] Sha256Hash(byte[] data)
    {
        using var sha = SHA256.Create();
        return sha.ComputeHash(data);
    }

    /// <summary>SHA256.HashData(Stream)（.NET 5+）的 net48 等价物。</summary>
    public static byte[] Sha256Hash(Stream stream)
    {
        using var sha = SHA256.Create();
        return sha.ComputeHash(stream);
    }

    /// <summary>SHA256.HashDataAsync + Convert.ToHexString 的 net48 同步等价物。</summary>
    public static string Sha256Hex(Stream stream) => ToHexString(Sha256Hash(stream));

    /// <summary>Convert.ToHexString（.NET 5+）的 net48 等价物。</summary>
    public static string ToHexString(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", string.Empty);

    /// <summary>Array.Fill（.NET Standard 2.1+）的 net48 等价物。</summary>
    public static void Fill<T>(T[] array, T value)
    {
        for (var i = 0; i < array.Length; i++)
        {
            array[i] = value;
        }
    }

    /// <summary>BigInteger(byte[], isUnsigned:true, isBigEndian:true) 的 net48 等价物。</summary>
    public static BigInteger BigEndianUnsignedBigInteger(byte[] bytes)
    {
        // net48 的 BigInteger(byte[]) 按小端有符号解析；反转字节并补一个 0 保证正数。
        var littleEndian = bytes.Reverse().Concat(new byte[] { 0 }).ToArray();
        return new BigInteger(littleEndian);
    }

    /// <summary>BigInteger.ToByteArray(isUnsigned:true, isBigEndian:true) 的 net48 等价物。</summary>
    public static byte[] BigEndianUnsignedBytes(BigInteger value)
    {
        var bytes = value.ToByteArray();
        var length = bytes.Length;
        while (length > 1 && bytes[length - 1] == 0)
        {
            length--;
        }

        var result = new byte[length];
        for (var i = 0; i < length; i++)
        {
            result[i] = bytes[length - 1 - i];
        }

        return result;
    }

    /// <summary>CryptographicOperations.FixedTimeEquals 的 net48 等价物。</summary>
    public static bool FixedTimeEquals(byte[] left, byte[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        var difference = 0;
        for (var i = 0; i < left.Length; i++)
        {
            difference |= left[i] ^ right[i];
        }

        return difference == 0;
    }

    /// <summary>HMACSHA256.HashData(key, source) 的 net48 等价物。</summary>
    public static byte[] HmacSha256(byte[] key, byte[] source)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(source);
    }

    /// <summary>File.Move(src, dst, overwrite:true) 的 net48 等价物。</summary>
    public static void MoveOverwrite(string source, string destination)
    {
        if (File.Exists(destination))
        {
            File.Delete(destination);
        }

        File.Move(source, destination);
    }

    /// <summary>string.Join(char, IEnumerable&lt;string&gt;) 的 net48 等价物。</summary>
    public static string Join(char separator, IEnumerable<string> values)
        => string.Join(separator.ToString(), values);

    /// <summary>string.Split(char, StringSplitOptions) 的 net48 等价物。</summary>
    public static string[] Split(string value, char separator, StringSplitOptions options)
        => value.Split(new[] { separator }, options);

    /// <summary>int.TryParse(ReadOnlySpan&lt;char&gt;, out int) 的 net48 等价物。</summary>
    public static bool TryParseInt(string text, out int result)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);

    /// <summary>string.Concat(ReadOnlySpan, string, ReadOnlySpan) 的 net48 等价物。</summary>
    public static string Concat(string left, string middle, string right)
        => string.Concat(left, middle, right);
}

// net48 没有 PriorityQueue<TElement,TPriority>（.NET 6+），提供等价的最小堆实现。
namespace System.Collections.Generic
{
    /// <summary>.NET 6 PriorityQueue 的 net48 最小实现：按优先级升序出队。</summary>
    internal sealed class PriorityQueue<TElement, TPriority>
    {
        private readonly List<(TElement Element, TPriority Priority)> _items = new();

        public int Count => _items.Count;

        public void Clear() => _items.Clear();

        public void Enqueue(TElement element, TPriority priority)
        {
            _items.Add((element, priority));
            var i = _items.Count - 1;
            var comparer = Comparer<TPriority>.Default;
            while (i > 0)
            {
                var parent = (i - 1) / 2;
                if (comparer.Compare(_items[i].Priority, _items[parent].Priority) >= 0)
                {
                    break;
                }

                (_items[i], _items[parent]) = (_items[parent], _items[i]);
                i = parent;
            }
        }

        public TElement Dequeue()
        {
            var result = _items[0].Element;
            var last = _items[_items.Count - 1];
            _items.RemoveAt(_items.Count - 1);
            if (_items.Count == 0)
            {
                return result;
            }

            _items[0] = last;
            var i = 0;
            var comparer = Comparer<TPriority>.Default;
            while (true)
            {
                var left = (2 * i) + 1;
                if (left >= _items.Count)
                {
                    break;
                }

                var right = left + 1;
                var smaller = right < _items.Count
                    && comparer.Compare(_items[right].Priority, _items[left].Priority) < 0
                        ? right
                        : left;
                if (comparer.Compare(_items[smaller].Priority, _items[i].Priority) >= 0)
                {
                    break;
                }

                (_items[i], _items[smaller]) = (_items[smaller], _items[i]);
                i = smaller;
            }

            return result;
        }
    }
}

/// <summary>
/// 集中系统版本判断：Win7(6.1) 软件渲染、分层窗口半透明伪影与 shcore.dll 缺失等
/// 兼容分支统一走这里，避免各窗口各写一份 OSVersion 判断或靠异常探测系统能力。
/// 用 ntdll!RtlGetVersion 而非 Environment.OSVersion：后者受 app.manifest supportedOS、
/// 兼容模式、组策略填充影响，不同 Win7 机器上可能报 6.0/6.2/6.3，导致按键反馈
/// 在"即时加深"与"下沉动画"之间漂移；RtlGetVersion 直接读内核真实版本，不受清单影响。
/// </summary>
internal static class OsCompat
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OsVersionInfoW
    {
        public uint dwOSVersionInfoSize;
        public uint dwMajorVersion;
        public uint dwMinorVersion;
        public uint dwBuildNumber;
        public uint dwPlatformId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szCSDVersion;
    }

    [DllImport("ntdll.dll", EntryPoint = "RtlGetVersion", ExactSpelling = true)]
    private static extern int RtlGetVersion(ref OsVersionInfoW info);

    private static readonly Version RealVersion = QueryRealVersion();

    private static Version QueryRealVersion()
    {
        try
        {
            var info = new OsVersionInfoW { dwOSVersionInfoSize = (uint)Marshal.SizeOf<OsVersionInfoW>() };
            if (RtlGetVersion(ref info) == 0 && info.dwMajorVersion > 0)
            {
                return new Version((int)info.dwMajorVersion, (int)info.dwMinorVersion, (int)info.dwBuildNumber);
            }
        }
        catch (Exception)
        {
            // 极端环境下回退到 Environment.OSVersion，绝不阻断启动。
        }

        return Environment.OSVersion.Version;
    }

    /// <summary>是否为 Windows 7 / Server 2008 R2（NT 6.1）。</summary>
    public static bool IsWin7 => RealVersion.Major == 6 && RealVersion.Minor == 1;

    /// <summary>是否支持 shcore.dll 的 GetDpiForMonitor（Win8.1 / NT 6.3 起提供）。</summary>
    public static bool HasShcoreDpi => RealVersion >= new Version(6, 3);
}
