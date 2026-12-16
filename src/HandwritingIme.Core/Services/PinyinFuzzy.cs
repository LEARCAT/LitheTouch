using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>生成模糊音等价形式。默认关闭时只返回原音节。</summary>
public static class PinyinFuzzy
{
    private const int MaxVariants = 8;

    public static IReadOnlyList<string> Variants(string? syllable, FuzzyPinyinOptions? options)
    {
        if (string.IsNullOrEmpty(syllable))
        {
            return Array.Empty<string>();
        }

        if (options is null || !options.AnyEnabled)
        {
            return new[] { syllable };
        }

        var variants = new List<string> { syllable };

        if (options.ZhZ)
        {
            AddInitialVariants(variants, "zh", "z");
        }

        if (options.ChC)
        {
            AddInitialVariants(variants, "ch", "c");
        }

        if (options.ShS)
        {
            AddInitialVariants(variants, "sh", "s");
        }

        if (options.NL)
        {
            AddInitialVariants(variants, "n", "l");
        }

        if (options.AnAng)
        {
            AddFinalVariants(variants, "an", "ang");
        }

        if (options.EnEng)
        {
            AddFinalVariants(variants, "en", "eng");
        }

        if (options.InIng)
        {
            AddFinalVariants(variants, "in", "ing");
        }

        return variants.Distinct(StringComparer.Ordinal).Take(MaxVariants).ToArray();
    }

    private static void AddInitialVariants(List<string> variants, string first, string second)
    {
        foreach (var value in variants.ToArray())
        {
            if (value.StartsWith(first, StringComparison.Ordinal))
            {
                VariantsAdd(variants, second + value[first.Length..]);
            }
            else if (value.StartsWith(second, StringComparison.Ordinal))
            {
                VariantsAdd(variants, first + value[second.Length..]);
            }
        }
    }

    private static void AddFinalVariants(List<string> variants, string shortFinal, string longFinal)
    {
        foreach (var value in variants.ToArray())
        {
            if (value.EndsWith(longFinal, StringComparison.Ordinal))
            {
                VariantsAdd(variants, value[..^1]);
            }
            else if (value.EndsWith(shortFinal, StringComparison.Ordinal))
            {
                VariantsAdd(variants, value + "g");
            }
        }
    }

    private static void VariantsAdd(List<string> variants, string value)
    {
        if (!string.IsNullOrEmpty(value) && !variants.Contains(value, StringComparer.Ordinal))
        {
            variants.Add(value);
        }
    }
}
