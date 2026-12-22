using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

/// <summary>本轮新增功能的核心逻辑回归：分词、自动主题、轻格分窗配色、主流词库导入。</summary>
public class RecentFeatureTests
{
    [Fact]
    public void ThemeAuto_SurvivesNormalizeCloneAndJson()
    {
        var settings = new AppSettings { Theme = ThemeMode.Auto, IconTone = IconTone.InkBlue }.Normalize();

        Assert.Equal(ThemeMode.Auto, settings.Theme);
        Assert.Equal(IconTone.InkBlue, settings.IconTone);
        Assert.Equal(ThemeMode.Auto, settings.Clone().Theme);

        var json = System.Text.Json.JsonSerializer.Serialize(settings);
        var restored = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json,
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(restored);
        Assert.Equal(ThemeMode.Auto, restored!.Theme);
        Assert.Equal(IconTone.InkBlue, restored.IconTone);
    }

    [Theory]
    [InlineData("pack://application:,,,/HandwritingIme;component/Views/Themes/Light.xaml", true, false)]
    [InlineData("pack://application:,,,/HandwritingIme;component/Views/Themes/Dark.xaml", true, false)]
    [InlineData("pack://application:,,,/HandwritingIme;component/Views/Themes/KeyStyles/ColorfulLight.xaml", false, true)]
    [InlineData("pack://application:,,,/HandwritingIme;component/Views/Themes/KeyStyles/Classic.xaml", false, true)]
    [InlineData(null, false, false)]
    public void ThemeAndKeyStyleDictionaries_AreDisjoint(string? source, bool isTheme, bool isKeyStyle)
    {
        Assert.Equal(isTheme, ResourceDictionaryPaths.IsTheme(source));
        Assert.Equal(isKeyStyle, ResourceDictionaryPaths.IsKeyStyle(source));
        // 主题替换绝不能把皮肤字典当成主题删掉，否则所有皮肤退化成默认浅灰。
        Assert.False(isTheme && isKeyStyle);
    }

    [Fact]
    public void FloatingBallShape_SurvivesNormalizeCloneAndJson()
    {
        var settings = new AppSettings
        {
            FloatingBallShape = FloatingBallShape.Square,
            IconTone = IconTone.InkBlue,
        }.Normalize();

        Assert.Equal(FloatingBallShape.Square, settings.FloatingBallShape);
        Assert.Equal(FloatingBallShape.Square, settings.Clone().FloatingBallShape);

        var json = System.Text.Json.JsonSerializer.Serialize(settings);
        var restored = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json,
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(restored);
        Assert.Equal(FloatingBallShape.Square, restored!.FloatingBallShape);
    }

    [Fact]
    public void FloatingBallIcon_SurvivesNormalizeCloneAndJson()
    {
        var settings = new AppSettings
        {
            FloatingBallIcon = FloatingBallIcon.Mouse,
            IconTone = IconTone.Gray,
        }.Normalize();

        Assert.Equal(FloatingBallIcon.Mouse, settings.FloatingBallIcon);
        Assert.Equal(FloatingBallIcon.Mouse, settings.Clone().FloatingBallIcon);

        var json = System.Text.Json.JsonSerializer.Serialize(settings);
        var restored = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json,
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(restored);
        Assert.Equal(FloatingBallIcon.Mouse, restored!.FloatingBallIcon);

        // 鼠标彩底图案同样能持久化。
        var vivid = new AppSettings { FloatingBallIcon = FloatingBallIcon.MouseVivid }.Normalize();
        Assert.Equal(FloatingBallIcon.MouseVivid, vivid.FloatingBallIcon);
        Assert.Equal(FloatingBallIcon.MouseVivid, vivid.Clone().FloatingBallIcon);

        // 新默认「钢笔」图案同样能持久化。
        var fountain = new AppSettings { FloatingBallIcon = FloatingBallIcon.FountainPen }.Normalize();
        Assert.Equal(FloatingBallIcon.FountainPen, fountain.FloatingBallIcon);
        Assert.Equal(FloatingBallIcon.FountainPen, fountain.Clone().FloatingBallIcon);

        // 原默认「手写笔」样式保留且可持久化。
        var pen = new AppSettings { FloatingBallIcon = FloatingBallIcon.Pen }.Normalize();
        Assert.Equal(FloatingBallIcon.Pen, pen.FloatingBallIcon);

        // 损坏枚举值回退到默认钢笔。
        var broken = new AppSettings { FloatingBallIcon = (FloatingBallIcon)99 }.Normalize();
        Assert.Equal(FloatingBallIcon.FountainPen, broken.FloatingBallIcon);
    }

    [Theory]
    [InlineData(KeyStyle.DarkGray, ThemeMode.Dark)]
    [InlineData(KeyStyle.VintageTypewriter, ThemeMode.Dark)]
    [InlineData(KeyStyle.Mechanical, ThemeMode.Light)]
    [InlineData(KeyStyle.SlateFunction, ThemeMode.Light)]
    [InlineData(KeyStyle.Classic, ThemeMode.Light)]
    [InlineData(KeyStyle.ColorfulLight, ThemeMode.Light)]
    [InlineData(KeyStyle.CreamNine, ThemeMode.Light)]
    [InlineData(KeyStyle.LotusPink, ThemeMode.Light)]
    public void AutoTheme_ResolvesByKeyStyle(KeyStyle style, ThemeMode expected)
        => Assert.Equal(expected, ThemeResolver.Resolve(ThemeMode.Auto, style));

    [Fact]
    public void ExplicitTheme_IgnoresKeyStyle()
        => Assert.Equal(ThemeMode.Dark, ThemeResolver.Resolve(ThemeMode.Dark, KeyStyle.Ios));

    [Fact]
    public void T9Segment_ForcesSyllableBoundary()
    {
        var entries = new[]
        {
            "西安\t800\txi an",
            "先\t1000\txian",
        };
        var syllables = CreateSyllables(entries);
        var syllableText = NmCompat.Join('\n', syllables.Select(pair => $"{pair.Key}\t{pair.Value}"));
        var lexicon = PinyinLexicon.Load(
            new StringReader(NmCompat.Join('\n', entries)),
            new StringReader(syllableText),
            new StringReader(string.Empty));
        var engine = new T9PinyinEngine(new PinyinEngine(lexicon), syllables);

        // 94 = xi, 26 = an。强制分节后只能切为 xi'an → 西安，而不是 xian → 先。
        var segmented = engine.QueryWithBreaks("94'26", 20);
        Assert.Contains(segmented.Candidates, candidate => candidate.Text == "西安");
        Assert.DoesNotContain(segmented.Candidates, candidate => candidate.Text == "先");

        var plain = engine.Query("9426", 20);
        Assert.Contains(plain.Candidates, candidate => candidate.Text == "先");
    }

    [Fact]
    public void DictionaryImport_TextFile_UsesWordPinyinOrder()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lithe-dict-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "中国 zhong guo\n西安 xi an\n# 注释\n", System.Text.Encoding.UTF8);
        try
        {
            var target = new UserPinyinDictionary();
            var result = DictionaryImportService.Import(path, target);

            Assert.True(result.HasEntries);
            Assert.Equal(2, target.Count);
            Assert.Equal("zhong guo", target.Snapshot().First(pair => pair.Key == "中国").Value.Pinyin);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DictionaryImport_TextFile_PrefersExistingUserFrequency()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lithe-dict-{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, "中国,zhong guo,9999\n", System.Text.Encoding.UTF8);
        try
        {
            var target = new UserPinyinDictionary();
            target.AddWord("中国", "zhong guo", 42);
            var result = DictionaryImportService.Import(path, target);

            Assert.Equal(1, result.Imported);
            Assert.Equal(42, target.GetCount("中国"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LitheZonesTone_SurvivesNormalizeCloneAndJson()
    {
        Assert.Equal(13, NmCompat.GetValues<IconTone>().Length);

        var settings = new AppSettings { IconTone = IconTone.DarkGreen }.Normalize();

        Assert.Equal(IconTone.DarkGreen, settings.IconTone);
        Assert.Equal(IconTone.DarkGreen, settings.Clone().IconTone);

        var json = System.Text.Json.JsonSerializer.Serialize(settings);
        var restored = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json);
        Assert.NotNull(restored);
        Assert.Equal(IconTone.DarkGreen, restored!.IconTone);
    }

    [Theory]
    [InlineData(KeyStyle.Classic, false)]
    [InlineData(KeyStyle.Ios, false)]
    [InlineData(KeyStyle.Flat, false)]
    [InlineData(KeyStyle.Raised, false)]
    [InlineData(KeyStyle.Mechanical, false)]
    [InlineData(KeyStyle.VintageTypewriter, true)]
    [InlineData(KeyStyle.DarkGray, true)]
    [InlineData(KeyStyle.ColorfulLight, false)]
    [InlineData(KeyStyle.SlateFunction, false)]
    [InlineData(KeyStyle.BaiduWhite, false)]
    [InlineData(KeyStyle.CreamNine, false)]
    public void AutoThemePalette_GeneratesFullPalettePerKeyStyle(KeyStyle style, bool isDark)
    {
        var palette = AutoThemePalette.For(style);

        Assert.Equal(isDark, palette.IsDark);
        foreach (var key in AutoThemePalette.ResourceKeys)
        {
            Assert.True(palette.Brushes.ContainsKey(key), $"{style} 缺少自动主题画刷 {key}");
            Assert.StartsWith("#", palette.Brushes[key]);
            Assert.Equal(7, palette.Brushes[key].Length);
        }
    }

    [Fact]
    public void AutoThemePalette_UsesDistinctPanelColorsPerStyle()
    {
        var panels = NmCompat.GetValues<KeyStyle>()
            .Select(style => AutoThemePalette.For(style).Brushes["PanelBackground"])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        // 每套键盘风格都要有自己的面板底色，而不是“自动 = 浅色 / 深色”两种。
        Assert.Equal(NmCompat.GetValues<KeyStyle>().Length, panels);
    }

    private static Dictionary<string, long> CreateSyllables(string[] entries)
    {
        var syllables = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var line in entries)
        {
            var parts = line.Split('\t');
            foreach (var syllable in parts[2].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                syllables[syllable] = syllables.GetValueOrDefault(syllable) + long.Parse(parts[1]);
            }
        }

        return syllables;
    }
}
