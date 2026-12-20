using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 「自动」主题的完整配色方案。
///
/// 不再把自动主题简化成“浅色 / 深色二选一”：每套键盘风格都有自己的底色、前景色、
/// 候选条与画布色，自动模式按当前键盘风格生成一整套匹配的面板配色。
/// 这里只放纯数据，App 层再把这些色值写成 DynamicResource 覆盖，
/// 保证键帽本身的颜色仍由对应的皮肤字典决定。
/// </summary>
public sealed record AutoThemePalette(bool IsDark, IReadOnlyDictionary<string, string> Brushes)
{
    /// <summary>顶层覆盖的资源名；关闭自动主题时按这个列表逐一移除。</summary>
    public static readonly IReadOnlyList<string> ResourceKeys = new[]
    {
        "PanelBackground",
        "PanelBorder",
        "PanelForeground",
        "SubtleForeground",
        "CanvasBackground",
        "CanvasBorder",
        "InkBrush",
        "CandidateBarBackground",
        "CandidateBackground",
        "CandidateHoverBackground",
        "ToolButtonBackground",
        "ToolButtonHoverBackground",
        "KeyboardBackdropBorderBrush",
        "TabActiveBackground",
        "TabActiveForeground",
        "SettingInputBackground",
        "SettingInputForeground",
        "SettingInputBorder",
        "SettingHoverBackground",
        "SettingButtonBackground",
        "SettingButtonForeground",
    };

    private static readonly AutoThemePalette ClassicPalette = Create(false, new[]
    {
        ("PanelBackground", "#F2F3F5"), ("PanelBorder", "#8F9399"),
        ("PanelForeground", "#262A2E"), ("SubtleForeground", "#6B7078"),
        ("CanvasBackground", "#FFFFFF"), ("CanvasBorder", "#DDE1E6"),
        ("InkBrush", "#1A1D21"), ("CandidateBarBackground", "#E9EBEE"),
        ("CandidateBackground", "#FFFFFF"), ("CandidateHoverBackground", "#F4F8FF"),
        ("ToolButtonBackground", "#E6E8EB"), ("ToolButtonHoverBackground", "#DDE0E4"),
        ("KeyboardBackdropBorderBrush", "#A9ACB1"),
        ("TabActiveBackground", "#FFFFFF"), ("TabActiveForeground", "#1F2328"),
        ("SettingInputBackground", "#FFFFFF"), ("SettingInputForeground", "#262A2E"),
        ("SettingInputBorder", "#C7CBD1"), ("SettingHoverBackground", "#F3F6FC"),
        ("SettingButtonBackground", "#E9EBEF"), ("SettingButtonForeground", "#262A2E"),
    });

    private static readonly AutoThemePalette IosPalette = Create(false, new[]
    {
        ("PanelBackground", "#EDF2F8"), ("PanelBorder", "#AEBACD"),
        ("PanelForeground", "#232C38"), ("SubtleForeground", "#5F6C7C"),
        ("CanvasBackground", "#FFFFFF"), ("CanvasBorder", "#DBE3ED"),
        ("InkBrush", "#1A2230"), ("CandidateBarBackground", "#E2E9F3"),
        ("CandidateBackground", "#FFFFFF"), ("CandidateHoverBackground", "#EBF3FF"),
        ("ToolButtonBackground", "#E3E9F2"), ("ToolButtonHoverBackground", "#D3DCE9"),
        ("KeyboardBackdropBorderBrush", "#A6B2C3"),
        ("TabActiveBackground", "#FFFFFF"), ("TabActiveForeground", "#1F2B3A"),
        ("SettingInputBackground", "#FFFFFF"), ("SettingInputForeground", "#232C38"),
        ("SettingInputBorder", "#C3CEDD"), ("SettingHoverBackground", "#EEF4FC"),
        ("SettingButtonBackground", "#E2E9F3"), ("SettingButtonForeground", "#232C38"),
    });

    private static readonly AutoThemePalette FlatPalette = Create(false, new[]
    {
        ("PanelBackground", "#E9EDF2"), ("PanelBorder", "#A4ADBA"),
        ("PanelForeground", "#252A31"), ("SubtleForeground", "#626B78"),
        ("CanvasBackground", "#FFFFFF"), ("CanvasBorder", "#D7DDE5"),
        ("InkBrush", "#1B2027"), ("CandidateBarBackground", "#DFE5ED"),
        ("CandidateBackground", "#FFFFFF"), ("CandidateHoverBackground", "#EEF3FA"),
        ("ToolButtonBackground", "#DDE3EB"), ("ToolButtonHoverBackground", "#CDD5E0"),
        ("KeyboardBackdropBorderBrush", "#9FAAB8"),
        ("TabActiveBackground", "#FFFFFF"), ("TabActiveForeground", "#202832"),
        ("SettingInputBackground", "#FFFFFF"), ("SettingInputForeground", "#252A31"),
        ("SettingInputBorder", "#C0C8D3"), ("SettingHoverBackground", "#F1F5FA"),
        ("SettingButtonBackground", "#E3E9F0"), ("SettingButtonForeground", "#252A31"),
    });

    private static readonly AutoThemePalette RaisedPalette = Create(false, new[]
    {
        ("PanelBackground", "#E8EBF0"), ("PanelBorder", "#9EA7B3"),
        ("PanelForeground", "#252A30"), ("SubtleForeground", "#616A76"),
        ("CanvasBackground", "#FFFFFF"), ("CanvasBorder", "#D6DCE3"),
        ("InkBrush", "#1B2026"), ("CandidateBarBackground", "#DFE4EA"),
        ("CandidateBackground", "#FFFFFF"), ("CandidateHoverBackground", "#EEF3FA"),
        ("ToolButtonBackground", "#DCE2EA"), ("ToolButtonHoverBackground", "#CCD4DF"),
        ("KeyboardBackdropBorderBrush", "#9AA4B2"),
        ("TabActiveBackground", "#FFFFFF"), ("TabActiveForeground", "#202830"),
        ("SettingInputBackground", "#FFFFFF"), ("SettingInputForeground", "#262A2E"),
        ("SettingInputBorder", "#C2C8D0"), ("SettingHoverBackground", "#F1F4F9"),
        ("SettingButtonBackground", "#E6EAF0"), ("SettingButtonForeground", "#262A2E"),
    });

    private static readonly AutoThemePalette MechanicalPalette = Create(false, new[]
    {
        // 机械轴体：轴座偏深，但键面仍是浅色，面板走带一点青灰的冷色与青轴呼应。
        ("PanelBackground", "#EDF0F0"), ("PanelBorder", "#9DA8A6"),
        ("PanelForeground", "#202A29"), ("SubtleForeground", "#5D6C69"),
        ("CanvasBackground", "#FFFFFF"), ("CanvasBorder", "#D8E0DE"),
        ("InkBrush", "#17211F"), ("CandidateBarBackground", "#E2E8E6"),
        ("CandidateBackground", "#FFFFFF"), ("CandidateHoverBackground", "#E9F6F2"),
        ("ToolButtonBackground", "#E1E7E5"), ("ToolButtonHoverBackground", "#D3DBD8"),
        ("KeyboardBackdropBorderBrush", "#8FA09C"), ("TabActiveBackground", "#FFFFFF"),
        ("TabActiveForeground", "#1D2927"), ("SettingInputBackground", "#FFFFFF"),
        ("SettingInputForeground", "#202A29"), ("SettingInputBorder", "#B9C6C2"),
        ("SettingHoverBackground", "#EDF7F4"), ("SettingButtonBackground", "#E1E7E5"),
        ("SettingButtonForeground", "#202A29"),
    });

    private static readonly AutoThemePalette VintagePalette = Create(true, new[]
    {
        ("PanelBackground", "#26231C"), ("PanelBorder", "#6F5F3E"),
        ("PanelForeground", "#F2EAD6"), ("SubtleForeground", "#C6B68F"),
        ("CanvasBackground", "#FFF8E7"), ("CanvasBorder", "#8C7A55"),
        ("InkBrush", "#2B2415"), ("CandidateBarBackground", "#302B22"),
        ("CandidateBackground", "#383327"), ("CandidateHoverBackground", "#48402E"),
        ("ToolButtonBackground", "#3A3428"), ("ToolButtonHoverBackground", "#4C4432"),
        ("KeyboardBackdropBorderBrush", "#7A6844"), ("TabActiveBackground", "#4A402D"),
        ("TabActiveForeground", "#F5E8C4"), ("SettingInputBackground", "#383327"),
        ("SettingInputForeground", "#F2EAD6"), ("SettingInputBorder", "#7A6844"),
        ("SettingHoverBackground", "#48402E"), ("SettingButtonBackground", "#3A3428"),
        ("SettingButtonForeground", "#F2EAD6"),
    });

    private static readonly AutoThemePalette DarkGrayPalette = Create(true, new[]
    {
        ("PanelBackground", "#2E2E31"), ("PanelBorder", "#55555A"),
        ("PanelForeground", "#F0F0F2"), ("SubtleForeground", "#B7B7BD"),
        ("CanvasBackground", "#3A3A3D"), ("CanvasBorder", "#55555A"),
        ("InkBrush", "#FFFFFF"), ("CandidateBarBackground", "#252527"),
        ("CandidateBackground", "#3A3A3E"), ("CandidateHoverBackground", "#46464B"),
        ("ToolButtonBackground", "#3A3A3E"), ("ToolButtonHoverBackground", "#4A4A50"),
        ("KeyboardBackdropBorderBrush", "#55555A"), ("TabActiveBackground", "#4B4B50"),
        ("TabActiveForeground", "#FFFFFF"), ("SettingInputBackground", "#3A3A3E"),
        ("SettingInputForeground", "#F0F0F2"), ("SettingInputBorder", "#66666C"),
        ("SettingHoverBackground", "#46464B"), ("SettingButtonBackground", "#3A3A3E"),
        ("SettingButtonForeground", "#F0F0F2"),
    });

    private static readonly AutoThemePalette ColorfulPalette = Create(false, new[]
    {
        ("PanelBackground", "#EAF6F7"), ("PanelBorder", "#9EC4C8"),
        ("PanelForeground", "#21363A"), ("SubtleForeground", "#55747A"),
        ("CanvasBackground", "#FFFFFF"), ("CanvasBorder", "#C9E2E5"),
        ("InkBrush", "#16292C"), ("CandidateBarBackground", "#DCF0F2"),
        ("CandidateBackground", "#FFFFFF"), ("CandidateHoverBackground", "#E9FBFC"),
        ("ToolButtonBackground", "#DCEEEF"), ("ToolButtonHoverBackground", "#CBDFE1"),
        ("KeyboardBackdropBorderBrush", "#95B8BC"), ("TabActiveBackground", "#FFFFFF"),
        ("TabActiveForeground", "#1B3034"), ("SettingInputBackground", "#FFFFFF"),
        ("SettingInputForeground", "#21363A"), ("SettingInputBorder", "#AFD0D4"),
        ("SettingHoverBackground", "#E8F8FA"), ("SettingButtonBackground", "#DCEEEF"),
        ("SettingButtonForeground", "#21363A"),
    });

    private static readonly AutoThemePalette SlatePalette = Create(false, new[]
    {
        ("PanelBackground", "#F0EAF8"), ("PanelBorder", "#B9A8D2"),
        ("PanelForeground", "#2E2840"), ("SubtleForeground", "#6A5F7A"),
        ("CanvasBackground", "#FFFFFF"), ("CanvasBorder", "#DCCFE9"),
        ("InkBrush", "#241E35"), ("CandidateBarBackground", "#E6DCF4"),
        ("CandidateBackground", "#FFFFFF"), ("CandidateHoverBackground", "#F3EBFC"),
        ("ToolButtonBackground", "#E7DDF3"), ("ToolButtonHoverBackground", "#D8C9EA"),
        ("KeyboardBackdropBorderBrush", "#AE9BC7"), ("TabActiveBackground", "#FFFFFF"),
        ("TabActiveForeground", "#2E2840"), ("SettingInputBackground", "#FFFFFF"),
        ("SettingInputForeground", "#2E2840"), ("SettingInputBorder", "#C9B8DE"),
        ("SettingHoverBackground", "#F2EAFB"), ("SettingButtonBackground", "#E7DDF3"),
        ("SettingButtonForeground", "#2E2840"),
    });

    private static readonly AutoThemePalette BaiduPalette = Create(false, new[]
    {
        ("PanelBackground", "#F7F8FA"), ("PanelBorder", "#AEB3BA"),
        ("PanelForeground", "#2D3137"), ("SubtleForeground", "#6C727A"),
        ("CanvasBackground", "#FFFFFF"), ("CanvasBorder", "#DFE2E6"),
        ("InkBrush", "#1D2126"), ("CandidateBarBackground", "#ECEFF2"),
        ("CandidateBackground", "#FFFFFF"), ("CandidateHoverBackground", "#F2F7FF"),
        ("ToolButtonBackground", "#E8EAEE"), ("ToolButtonHoverBackground", "#DBDEE3"),
        ("KeyboardBackdropBorderBrush", "#A9ACB1"), ("TabActiveBackground", "#FFFFFF"),
        ("TabActiveForeground", "#2D3137"), ("SettingInputBackground", "#FFFFFF"),
        ("SettingInputForeground", "#2D3137"), ("SettingInputBorder", "#C6CBD2"),
        ("SettingHoverBackground", "#F3F7FD"), ("SettingButtonBackground", "#E8EAEE"),
        ("SettingButtonForeground", "#2D3137"),
    });

    private static readonly AutoThemePalette CreamPalette = Create(false, new[]
    {
        ("PanelBackground", "#F7F2DF"), ("PanelBorder", "#CFC7A8"),
        ("PanelForeground", "#3C3D42"), ("SubtleForeground", "#77725D"),
        ("CanvasBackground", "#FFFDF6"), ("CanvasBorder", "#DFD7BE"),
        ("InkBrush", "#26272B"), ("CandidateBarBackground", "#EFE9D2"),
        ("CandidateBackground", "#FFFDF6"), ("CandidateHoverBackground", "#FBF7E8"),
        ("ToolButtonBackground", "#F0EAD5"), ("ToolButtonHoverBackground", "#E5DEC5"),
        ("KeyboardBackdropBorderBrush", "#CFC7A8"), ("TabActiveBackground", "#FFFDF6"),
        ("TabActiveForeground", "#3C3D42"), ("SettingInputBackground", "#FFFDF6"),
        ("SettingInputForeground", "#3C3D42"), ("SettingInputBorder", "#CFC7A8"),
        ("SettingHoverBackground", "#FBF6E4"), ("SettingButtonBackground", "#F0EAD5"),
        ("SettingButtonForeground", "#3C3D42"),
    });


    /// <summary>按键盘风格取一整套自动主题配色；未识别的风格回落到经典实体。</summary>














    private static readonly AutoThemePalette LotusPinkPalette = Create(false, new[]
    {
        ("PanelBackground", "#F7EDEC"), ("PanelBorder", "#D9CFCE"),
        ("PanelForeground", "#7A525C"), ("SubtleForeground", "#A88E95"),
        ("CanvasBackground", "#F8EEED"), ("CanvasBorder", "#E8DDDC"),
        ("InkBrush", "#734D57"), ("CandidateBarBackground", "#F7ECEB"),
        ("CandidateBackground", "#F8EEED"), ("CandidateHoverBackground", "#D8ADB6"),
        ("ToolButtonBackground", "#C88A98"), ("ToolButtonHoverBackground", "#D19FAA"),
        ("KeyboardBackdropBorderBrush", "#E8DDDC"), ("TabActiveBackground", "#F8EEED"),
        ("TabActiveForeground", "#7A525C"), ("SettingInputBackground", "#F8EEED"),
        ("SettingInputForeground", "#7A525C"), ("SettingInputBorder", "#D9CFCE"),
        ("SettingHoverBackground", "#D8ADB6"), ("SettingButtonBackground", "#C88A98"),
        ("SettingButtonForeground", "#7A525C"),
    });



    public static AutoThemePalette For(KeyStyle keyStyle) => keyStyle switch
    {
        KeyStyle.Ios => IosPalette,
        KeyStyle.Flat => FlatPalette,
        KeyStyle.Raised => RaisedPalette,
        KeyStyle.Mechanical => MechanicalPalette,
        KeyStyle.VintageTypewriter => VintagePalette,
        KeyStyle.DarkGray => DarkGrayPalette,
        KeyStyle.ColorfulLight => ColorfulPalette,
        KeyStyle.SlateFunction => SlatePalette,
        KeyStyle.BaiduWhite => BaiduPalette,
        KeyStyle.CreamNine => CreamPalette,
        KeyStyle.LotusPink => LotusPinkPalette,
        _ => ClassicPalette,
    };

    private static AutoThemePalette Create(bool isDark, (string Key, string Hex)[] brushes)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, hex) in brushes)
        {
            map[key] = hex;
        }

        return new AutoThemePalette(isDark, map);
    }
}
