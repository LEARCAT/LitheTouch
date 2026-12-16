// net48 兼容：以扩展方法补齐 .NET Core 的 string / dictionary API。
// 通过全局 using 引入命名空间，使所有工程现有调用点无需改动即可编译。

global using NmCompatExtensions;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace NmCompatExtensions;

/// <summary>.NET Core 的 string.Contains(string, StringComparison) / Replace 重载。</summary>
internal static class StringExtensions
{
    public static bool Contains(this string source, string value, StringComparison comparisonType)
        => source.IndexOf(value, comparisonType) >= 0;

    public static string Replace(this string source, string oldValue, string? newValue, StringComparison comparisonType)
    {
        if (comparisonType != StringComparison.Ordinal && comparisonType != StringComparison.OrdinalIgnoreCase)
        {
            throw new ArgumentOutOfRangeException(nameof(comparisonType));
        }

        var comparison = comparisonType == StringComparison.Ordinal
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;
        var result = source;
        var start = 0;
        while (true)
        {
            var index = result.IndexOf(oldValue, start, comparison);
            if (index < 0)
            {
                return result;
            }

            result = result.Remove(index, oldValue.Length)
                           .Insert(index, newValue ?? string.Empty);
            start = index + (newValue?.Length ?? 0);
            if (oldValue.Length == 0)
            {
                return result;
            }
        }
    }
}

/// <summary>.NET Core 的 CollectionExtensions.GetValueOrDefault。</summary>
internal static class DictionaryExtensions
{
    public static TValue GetValueOrDefault<TKey, TValue>(this IReadOnlyDictionary<TKey, TValue> dictionary, TKey key)
        => dictionary.TryGetValue(key, out var value) ? value : default!;

    public static TValue GetValueOrDefault<TKey, TValue>(this IReadOnlyDictionary<TKey, TValue> dictionary, TKey key, TValue defaultValue)
        => dictionary.TryGetValue(key, out var value) ? value : defaultValue;
}

/// <summary>ProcessStartInfo.ArgumentList / Process.WaitForExitAsync 的 net48 等价物。</summary>
internal static class ProcessExtensions
{
    public static void AddArgument(this ProcessStartInfo startInfo, string argument)
    {
        var quoted = NeedsQuotes(argument)
            ? "\"" + argument.Replace("\"", "\\\"") + "\""
            : argument;
        startInfo.Arguments = string.IsNullOrEmpty(startInfo.Arguments)
            ? quoted
            : startInfo.Arguments + " " + quoted;
    }

    private static bool NeedsQuotes(string value)
        => string.IsNullOrEmpty(value) || value.IndexOfAny(new[] { ' ', '\t', '"' }) >= 0;

    public static Task WaitForExitAsync(this Process process)
    {
        if (process.HasExited)
        {
            return Task.CompletedTask;
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => completion.TrySetResult(true);
        if (process.HasExited)
        {
            completion.TrySetResult(true);
        }

        return completion.Task;
    }
}

/// <summary>Stream.Write(ReadOnlySpan&lt;byte&gt;) 的 net48 等价物。</summary>
internal static class StreamExtensions
{
    public static void WriteBytes(this Stream stream, byte[] bytes) => stream.Write(bytes, 0, bytes.Length);
}
