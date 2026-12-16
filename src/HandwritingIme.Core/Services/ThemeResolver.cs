using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 主题解析纯逻辑：只决定「自动」主题使用哪一套明暗基准字典。
/// 完整的按风格配色在 <see cref="AutoThemePalette"/>，由 App 的 ThemeService
/// 写成 DynamicResource 覆盖；这里保留是为了显式主题与单元测试的向后兼容。
/// </summary>
public static class ThemeResolver
{
    /// <summary>把「自动」解析为实际明暗主题；显式选择保持不变。</summary>
    public static ThemeMode Resolve(ThemeMode theme, KeyStyle keyStyle)
    {
        if (theme != ThemeMode.Auto)
        {
            return theme;
        }

        // 只有键帽本身就是深色的皮肤才配深色面板。机械轴体虽然轴座偏深，
        // 键面仍是浅色立体键帽；深灰功能键也是浅键面 + 深色功能键，配深色底板
        // 会把按键层次整个吞掉。这两套统一走浅色，按样式本身显色。
        return keyStyle is KeyStyle.DarkGray or KeyStyle.VintageTypewriter
            ? ThemeMode.Dark
            : ThemeMode.Light;
    }
}
