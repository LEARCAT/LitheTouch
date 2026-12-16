namespace HandwritingIme.Core.Services;

/// <summary>
/// 主题 / 按键皮肤资源字典路径的判定规则。抽到 Core 是为了能用纯单元测试锁死
/// 「主题字典与皮肤字典不能互相误删」这条回归约束。
/// </summary>
public static class ResourceDictionaryPaths
{
    public const string ThemesPrefix = "/Views/Themes/";
    public const string KeyStylesPrefix = "/Views/Themes/KeyStyles/";

    /// <summary>是否为按键皮肤字典（KeyStyles 目录下，一律不算主题字典）。</summary>
    public static bool IsKeyStyle(string? source)
        => source is not null && source.Contains(KeyStylesPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>是否为浅色 / 深色主题字典；KeyStyles 目录优先排除。</summary>
    public static bool IsTheme(string? source)
    {
        if (source is null || IsKeyStyle(source) || !source.Contains(ThemesPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return source.EndsWith("/Light.xaml", StringComparison.OrdinalIgnoreCase)
            || source.EndsWith("/Dark.xaml", StringComparison.OrdinalIgnoreCase);
    }
}
