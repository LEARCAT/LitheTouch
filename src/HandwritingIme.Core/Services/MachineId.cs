using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 机器码原始硬件输入。由平台相关的采集层填充，核心算法只消费这些数据，便于单测。
/// </summary>
public sealed record HardwareSnapshot
{
    public string? BoardUuid { get; init; }
    public string? CpuId { get; init; }
    public string? DiskSerial { get; init; }
}

/// <summary>
/// 机器码计算结果。<see cref="IsValid"/> 为 false 时不应签发或激活。
/// </summary>
public sealed record MachineIdResult
{
    public bool IsValid { get; init; }
    public string Digits { get; init; } = string.Empty;
    public string Display { get; init; } = string.Empty;
    public int ValidComponentCount { get; init; }
    public string Error { get; init; } = string.Empty;
}

/// <summary>
/// 机器码算法：把稳定的硬件标识归一化后哈希，得到 20 位十进制数字，展示时分 5 段（每段 4 位）。
/// 不采网卡 MAC（易漂移），不采外接存储；假值（全 0 / 全 F / 占位串）一律过滤。
/// </summary>
public static class MachineId
{
    /// <summary>至少要有两类有效标识才允许生成，避免假值导致不同机器撞码。</summary>
    public const int MinimumValidComponents = 2;

    private static readonly HashSet<string> PlaceholderValues = new(StringComparer.OrdinalIgnoreCase)
    {
        // 集合内均为「去除非字母数字并大写」后的归一化形式，与 Normalize 的输出对齐。
        "NA", "NULL", "NONE", "UNKNOWN", "DEFAULT", "DEFAULTSTRING",
        "TOBEFILLEDBYOEM", "TOBEFILLEDBYOEM", "OEM",
        "SYSTEMSERIALNUMBER", "NOTAPPLICABLE", "INVALID", "0", "00000000",
    };

    public static MachineIdResult Compute(HardwareSnapshot snapshot)
    {
        var parts = new[]
        {
            Normalize(snapshot.BoardUuid),
            Normalize(snapshot.CpuId),
            Normalize(snapshot.DiskSerial),
        }.Where(part => part is not null).Select(part => part!).ToArray();

        if (parts.Length < MinimumValidComponents)
        {
            return new MachineIdResult
            {
                IsValid = false,
                ValidComponentCount = parts.Length,
                Error = $"有效硬件标识不足 {MinimumValidComponents} 类（当前 {parts.Length} 类），无法生成机器码。",
            };
        }

        // 排序保证采集顺序变化时结果稳定；用分隔符Join避免拼接歧义。
        Array.Sort(parts, StringComparer.Ordinal);
        var source = NmCompat.Join('|', parts);
        var hash = NmCompat.Sha256Hash(Encoding.UTF8.GetBytes(source));

        // 取整个哈希作为大整数，对 10^20 取模，保证恰好 20 位十进制数字。
        var modulus = BigInteger.Pow(10, 20);
        var value = NmCompat.BigEndianUnsignedBigInteger(hash) % modulus;
        var digits = value.ToString("D20", CultureInfo.InvariantCulture);

        return new MachineIdResult
        {
            IsValid = true,
            Digits = digits,
            Display = Format(digits),
            ValidComponentCount = parts.Length,
        };
    }

    /// <summary>把带分隔符的展示码规整为 20 位纯数字；输入非法返回 null。</summary>
    public static string? NormalizeDisplay(string? display)
    {
        if (string.IsNullOrWhiteSpace(display))
        {
            return null;
        }

        var digits = new string(display.Where(char.IsDigit).ToArray());
        return digits.Length == 20 && digits.All(c => c is >= '0' and <= '9')
            ? digits
            : null;
    }

    public static string Format(string digits)
    {
        if (digits.Length != 20)
        {
            return digits;
        }

        return NmCompat.Join('-', Enumerable.Range(0, 5).Select(i => digits.Substring(i * 4, 4)));
    }

    private static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var value = new string(raw.Trim()
            .Where(c => NmCompat.IsAsciiLetterOrDigit(c))
            .Select(char.ToUpperInvariant)
            .ToArray());

        if (value.Length < 4 || PlaceholderValues.Contains(value))
        {
            return null;
        }

        // 全 0 / 全 F 视为假值。
        if (value.All(c => c == '0') || value.All(c => c == 'F'))
        {
            return null;
        }

        return value;
    }
}
