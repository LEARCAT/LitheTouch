using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 虚拟键盘布局：26 键 QWERTY、9 键 T9、3×4 数字键盘、分页标点符号、五笔画键盘。
/// 纯数据 + 纯函数，视图层只负责渲染，方便在 Linux 上单测。
///
/// 统一规格（所有键盘面一致，切换面板时高度不变）：
/// <list type="bullet">
/// <item>行数：<see cref="RowCount"/> = 5 行；</item>
/// <item>键高 / 键宽基准：<see cref="KeySize"/>（四档 40 / 46 / 54 / 62 DIP，下限 40）；</item>
/// <item>行间距：<see cref="Gap"/>；外边距：<see cref="Padding"/>；键帽内边距：<see cref="KeyPadding"/>；</item>
/// <item>横向单位：<see cref="UnitWeight"/>（10 单位 = 1 个标准键宽），
///       整页共用 <see cref="PageUnits"/> 换算，列宽在 26 键 / 9 键 / 数字 / 标点 / 笔画面之间一致；</item>
/// <item>字号层级：主标签 <see cref="LabelFontSize"/>，副标签 <see cref="SecondaryFontSize"/>；</item>
/// <item>圆角：视图层 KeyButtonStyle 统一 4 DIP（键帽），键盘底板 8 DIP，不随档位变化。</item>
/// </list>
///
/// 键位分区按「多文输入法」参考图重排（800 DIP 宽的参考键盘实测比例，换算成 10 单位的键宽）：
/// <list type="bullet">
/// <item>字母区仍是标准错位：第二排右移 1/2 键宽（参考图 A 行起于 Q/W 之间），
///       第三排左端放 1.5 键宽的功能键（Shift，对应参考图的「分词」），右端放 1.5 键宽的退格；</item>
/// <item>底行按参考图排布：符号(1.5) · 中英(1.5) · ，(1) · 空格(2) · 。(1) · ，.!12(1.5) · 回车(1.5)，
///       合计正好 10 个标准键宽，空格只有 2 键宽（不是旧版的 4.5 键宽）；</item>
/// <item>数字面为「竖排运算符 + 3 列数字 + 功能列」，9 键面为「竖排标点 + 3 列字母组 + 功能列」；</item>
/// <item>笔画面五个笔画键更宽（2.4 键宽），标点键 2 键宽，底行空格 / 上屏各 4 键宽。</item>
/// </list>
/// </summary>
public static class VirtualKeyboardLayouts
{
    /// <summary>符号分类数（历史名称保留；现按站点原始分类动态给出，含 25 类）。</summary>
    public static int SymbolPageCount => SymbolCatalog.Titles.Length;

    /// <summary>符号目录来自 lddgo，各分类容量不同：◀▶ 只在当前分类内翻页。</summary>
    public static int SymbolPageCountOf(int category) => SymbolCatalog.PageCountOf(category);

    public const int MinimumTouchTarget = 40;

    /// <summary>所有键盘面统一 5 行——这是“切面不变高”的唯一来源。</summary>
    public const int RowCount = 5;

    /// <summary>标准键宽的权重：10 个权重单位 = 1 个字母键宽，宽键按比例取 15 / 20 / 24。</summary>
    public const int UnitWeight = 10;

    /// <summary>1.5 键宽的功能键（Shift / 退格 / 回车 / 中英 / 符号 / ，.!12）。参考图中同列功能键明显更宽。</summary>
    public const int FunctionKeyWeight = 15;

    /// <summary>空格键权重：参考图底行被 7 个键分割，空格只占 2 个标准键宽。</summary>
    public const int SpaceKeyWeight = 20;

    /// <summary>2 键宽的键（笔画面的标点、数字面的空格 / 返回）。</summary>
    public const int WideKeyWeight = 20;

    /// <summary>笔画面的五个笔画键：比普通键宽 1.4 倍（参考图里“一”明显比“丨/丿”宽，这里取统一 2.4 键宽）。</summary>
    public const int StrokeKeyWeight = 24;

    /// <summary>参考图 9 键 / 笔画面最左的竖排标点列：前三行里堆 4 个可点小格。</summary>
    private static readonly VirtualKeyboardKey PunctuationStackKey = new(
        "，。！？",
        KeyboardKeyAction.Text,
        Weight: 30,
        RowSpan: 3,
        Stack: new[]
        {
            new VirtualKeyboardKey("，", KeyboardKeyAction.Text, "，", Weight: 30, Ascii: ","),
            new VirtualKeyboardKey("。", KeyboardKeyAction.Text, "。", Weight: 30, Ascii: "."),
            new VirtualKeyboardKey("！", KeyboardKeyAction.Text, "！", Weight: 30, Ascii: "!"),
            new VirtualKeyboardKey("？", KeyboardKeyAction.Text, "？", Weight: 30, Ascii: "?"),
        });

    /// <summary>数字面最左的竖排运算符列：前三行堆 + / - / × / / 四个小格。</summary>
    private static readonly VirtualKeyboardKey MathOperatorStackKey = new(
        "+-×/",
        KeyboardKeyAction.Text,
        Weight: 30,
        RowSpan: 3,
        Stack: new[]
        {
            new VirtualKeyboardKey("+", KeyboardKeyAction.Text, "+", Weight: 30, Ascii: "+"),
            new VirtualKeyboardKey("-", KeyboardKeyAction.Text, "-", Weight: 30, Ascii: "-"),
            new VirtualKeyboardKey("×", KeyboardKeyAction.Text, "×", Weight: 30, Ascii: "*"),
            new VirtualKeyboardKey("/", KeyboardKeyAction.Text, "/", Weight: 30, Ascii: "/"),
        });

    /// <summary>
    /// 符号面板分类与符号页统一由 <see cref="SymbolCatalog"/> 提供：
    /// 数据抓取自 lddgo 特殊符号大全（排除埃及象形文字），每类页数不同。
    /// </summary>
    /// <summary>中文标点 → 英文模式下的半角形式（没有对应半角时原样输出）。</summary>
    private static readonly IReadOnlyDictionary<string, string> AsciiPunctuation =
        new Dictionary<string, string>
        {
            ["，"] = ",",
            ["。"] = ".",
            ["？"] = "?",
            ["！"] = "!",
            ["；"] = ";",
            ["："] = ":",
            ["“"] = "\"",
            ["”"] = "\"",
            ["‘"] = "'",
            ["’"] = "'",
            ["（"] = "(",
            ["）"] = ")",
            ["《"] = "<",
            ["》"] = ">",
            ["—"] = "-",
            ["…"] = "...",
        };

    /// <summary>
    /// 26 键 QWERTY（数字行 + 参考图四行）。字母区采用参考图的错位与功能键摆位：
    /// 第二排（asdf…）右移 1/2 键宽、行尾留 1/2 键宽空档；
    /// 第三排左端是 1.5 键宽的 Shift（对应参考图「分词」位），右端是 1.5 键宽退格；
    /// 底行：符号 · 中英 · ，· 空格 · 。· ，.!12 · 回车。
    /// <paramref name="shift"/> 只影响字母大小写显示。
    /// <paramref name="englishWordMode"/> 为 null 表示拼音面（保留「分词」）；
    /// false 表示英文字母直上屏面（键帽由 <paramref name="englishUpper"/> 决定「小写 / 大写」）；
    /// true 表示英文单词候选面（键帽「单词」）。
    /// <paramref name="englishUpper"/> 仅在英文字母直上屏面生效：true 键帽显示大写字母、键位标签「大写」，
    /// false 显示小写字母、标签「小写」。用户要求大小写以这个键为准，忽略物理 CapsLock / Shift。
    /// </summary>
    public static VirtualKeyboardPage BuildLetters(bool shift = false, bool? englishWordMode = null, bool englishUpper = false)
        => !shift && englishWordMode is null && !englishUpper
            ? DefaultLettersPage
            : BuildLettersCore(shift, englishWordMode, englishUpper);

    private static VirtualKeyboardPage BuildLettersCore(bool shift, bool? englishWordMode, bool englishUpper)
    {
        // 拼音面保留「分词」；英文单词面保留「单词」（单词模式由「英文·中」双击进入）；
        // 英文直上屏面改为「小写 / 大写」切换键（大小写以本键为准）。
        var englishModeKey = englishWordMode is null
            ? new VirtualKeyboardKey("分词", KeyboardKeyAction.Segment, Weight: FunctionKeyWeight)
            : englishWordMode.Value
                ? new VirtualKeyboardKey("单词", KeyboardKeyAction.WordModeToggle, Weight: FunctionKeyWeight)
                : new VirtualKeyboardKey(englishUpper ? "大写" : "小写", KeyboardKeyAction.WordModeToggle, Weight: FunctionKeyWeight);
        // 参考图（800 DIP）实测：26 键面只有 4 行，没有数字行——数字走独立的「数字」面板。
        // 第二排 A 行右移 1/2 键宽、行尾留 1/2 键宽空档；
        // 第三排左端 1.5 键宽 Shift（参考图「分词」位）、右端 1.5 键宽退格；
        // 底行 符号 · 中·英 · ，· 空格 · 。· ，.!12 · 回车 合计 10 键宽。
        // 英文直上屏面：键帽大小写以 englishUpper 为准（用户要求忽略物理 CapsLock / Shift）；
        // 拼音面与英文单词面仍沿用 shift 参数（单词面键帽大小写由 Shift 临时决定即可）。
        var letterUpper = englishWordMode == false ? englishUpper : shift;
        var rows = new List<VirtualKeyRow>
        {
            LetterRow("qwertyuiop", letterUpper),
            Row(
                0.5,
                Letter('a', letterUpper), Letter('s', letterUpper), Letter('d', letterUpper), Letter('f', letterUpper),
                Letter('g', letterUpper), Letter('h', letterUpper), Letter('j', letterUpper), Letter('k', letterUpper),
                Letter('l', letterUpper)),
            Row(
                englishModeKey,
                Letter('z', letterUpper), Letter('x', letterUpper), Letter('c', letterUpper), Letter('v', letterUpper),
                Letter('b', letterUpper), Letter('n', letterUpper), Letter('m', letterUpper),
                new VirtualKeyboardKey("⌫", KeyboardKeyAction.Backspace, Weight: FunctionKeyWeight)),
            Row(
                new VirtualKeyboardKey("符号", KeyboardKeyAction.SwitchLayout, nameof(VirtualKeyboardLayout.Symbols), FunctionKeyWeight),
                new VirtualKeyboardKey("中文·英", KeyboardKeyAction.SwitchLanguage, Weight: FunctionKeyWeight),
                Punctuation("，"),
                new VirtualKeyboardKey("空格", KeyboardKeyAction.Space, Weight: SpaceKeyWeight),
                Punctuation("。"),
                new VirtualKeyboardKey(".!12", KeyboardKeyAction.SwitchLayout, nameof(VirtualKeyboardLayout.Numbers), FunctionKeyWeight),
                new VirtualKeyboardKey("回车", KeyboardKeyAction.Enter, Weight: FunctionKeyWeight)),
        };

        return new VirtualKeyboardPage(VirtualKeyboardLayout.Letters, letterUpper ? "英文大写" : "拼音 / 英文", rows);
    }

    /// <summary>
    /// 9 键 T9：2-9 对应字母组（键面显示 ABC…WXYZ，编码仍是 2..9），空格在底行；
    /// 参考图分区：左列竖排标点、3 列字母组、右列 ⌫ / 重输 / ?! / 回车，4 行。
    /// </summary>
    public static VirtualKeyboardPage BuildNineKey() => DefaultNineKeyPage;

    private static VirtualKeyboardPage BuildNineKeyCore()
    {
        // 参考图（第 14 张）：4 行 × 5 列——最左竖排标点列（前三行）、3 列字母组、
        // 最右功能列（⌫ / 重输 / ?! / 回车），底行 符号 · 中·英 · 空格 · ，.!12 · 回车。
        // 列宽按参考图实测换算：22 / 35 / 36 / 34 / 23。
        var rows = new List<VirtualKeyRow>
        {
            Row(
                PunctuationStackKey,
                new VirtualKeyboardKey("分词", KeyboardKeyAction.Segment, Weight: 35),
                T9Key("2", "ABC", 36),
                T9Key("3", "DEF", 34),
                new VirtualKeyboardKey("⌫", KeyboardKeyAction.Backspace, Weight: 23)),
            Row(
                T9Key("4", "GHI", 35),
                T9Key("5", "JKL", 36),
                T9Key("6", "MNO", 34),
                new VirtualKeyboardKey("清空", KeyboardKeyAction.ClearCode, Weight: 23)),
            Row(
                T9Key("7", "PQRS", 35),
                T9Key("8", "TUV", 36),
                T9Key("9", "WXYZ", 34),
                new VirtualKeyboardKey("？！", KeyboardKeyAction.Text, "？", Weight: 23, Ascii: "?")),
            Row(
                new VirtualKeyboardKey("符号", KeyboardKeyAction.SwitchLayout, nameof(VirtualKeyboardLayout.Symbols), 30),
                // 九宫格这一格保留「中·英」：拼音 ⇄ 英文切换（用户确认改回去）。
                new VirtualKeyboardKey("中·英", KeyboardKeyAction.SwitchLanguage, Weight: 35),
                new VirtualKeyboardKey("空格", KeyboardKeyAction.Space, Weight: 36),
                new VirtualKeyboardKey("，.!12", KeyboardKeyAction.SwitchLayout, nameof(VirtualKeyboardLayout.Numbers), 34),
                new VirtualKeyboardKey("回车", KeyboardKeyAction.Enter, Weight: 23)),
        };

        return new VirtualKeyboardPage(VirtualKeyboardLayout.Letters, "九键拼音", rows);
    }

    /// <summary>
    /// 数字键盘：严格按参考图排成「竖排运算符 + 3 列数字 + 功能列」。
    /// 前三行左列是 + / - / × / / 四个可点小格，数字 1..9 居中三列，右列是 ⌫ / 0 / .；
    /// 底行是 符号 · 表情(^_^) · 空格 · 返回 · 回车。
    /// </summary>
    /// <param name="returnLabel">返回键文字，统一为「返回」。</param>
    /// <param name="returnTarget">保留参数以兼容旧调用；实际目标面由 ViewModel 记住进入前的面并还原。</param>
    public static VirtualKeyboardPage BuildNumbers(string returnLabel = "返回", string returnTarget = "Letters")
        => returnLabel == "返回"
            ? DefaultNumbersPage
            : BuildNumbersCore(returnLabel);

    private static VirtualKeyboardPage BuildNumbersCore(string returnLabel)
    {
        // 参考图（用户 2026-12-14 截图）：4 行 × 5 列；列宽权重 30 / 34 / 34 / 34 / 29。
        // 左列跨前三行堆四个运算符，10 个数字键仍是直接上屏，不走拼音候选。
        var rows = new List<VirtualKeyRow>
        {
            Row(
                MathOperatorStackKey,
                Digit("1", 34), Digit("2", 34), Digit("3", 34),
                new VirtualKeyboardKey("⌫", KeyboardKeyAction.Backspace, Weight: 29)),
            Row(
                Digit("4", 34), Digit("5", 34), Digit("6", 34),
                Digit("0", 29)),
            Row(
                Digit("7", 34), Digit("8", 34), Digit("9", 34),
                new VirtualKeyboardKey(".", KeyboardKeyAction.Text, ".", Weight: 29, Ascii: ".", VirtualKey: 0xBE)),
            Row(
                new VirtualKeyboardKey("符号", KeyboardKeyAction.SwitchLayout, nameof(VirtualKeyboardLayout.Symbols), 30),
                new VirtualKeyboardKey("^_^", KeyboardKeyAction.SwitchLayout, "Emoji", Weight: 34),
                new VirtualKeyboardKey("空格", KeyboardKeyAction.Space, Weight: 34),
                new VirtualKeyboardKey(returnLabel, KeyboardKeyAction.SwitchLayout, "Return", Weight: 34),
                new VirtualKeyboardKey("回车", KeyboardKeyAction.Enter, Weight: 29)),
        };

        return new VirtualKeyboardPage(VirtualKeyboardLayout.Numbers, "数字", rows);
    }

    /// <summary>
    /// 五笔画专用键盘：横竖撇点折 + 通配 + 空格 / 退格 / 一次性组词分隔符，
    /// 其余空位用常用中文标点补满（，。？！、；：“”‘’（）《》—…～），
    /// 5 行与其他面同高；每行权重合计相同（120），切面时列宽不跳动。
    /// 比例取自参考图：笔画键 2.4 键宽、标点键 2 键宽、底行空格 / 上屏各 4 键宽。
    /// </summary>
    public static VirtualKeyboardPage BuildStrokes() => DefaultStrokesPage;

    private static VirtualKeyboardPage BuildStrokesCore()
    {
        // 参考图（第 3 张）：4 行 × 6 列（A 竖排标点 / B C D 笔画区 / 空档 / E 功能列）。
        // 列宽实测换算：30 / 35 / 27 / 26 / 空档 20 / 28。
        var rows = new List<VirtualKeyRow>
        {
            Row(
                PunctuationStackKey,
                Stroke("一", "横", 0x31, 35),
                Stroke("丨", "竖", 0x32, 27),
                Stroke("丿", "撇", 0x33, 26),
                Spacer(20),
                new VirtualKeyboardKey("⌫", KeyboardKeyAction.Backspace, Weight: 28)),
            Row(
                Stroke("丶", "点", 0x34, 35),
                Stroke("フ", "折", 0x35, 27),
                new VirtualKeyboardKey("＊", KeyboardKeyAction.Wildcard, Weight: 26, VirtualKey: 0x30, SecondaryLabel: "通配"),
                Spacer(20),
                new VirtualKeyboardKey("重输", KeyboardKeyAction.ClearCode, Weight: 28)),
            Row(
                new VirtualKeyboardKey("组词", KeyboardKeyAction.GroupWord, Weight: 35, ShowLabel: true),
                Punctuation("：", 27),
                Punctuation("；", 26),
                Spacer(20),
                // 一次点击同时上屏一对全角括号；英文态输出半角 ()。
                new VirtualKeyboardKey("（）", KeyboardKeyAction.Text, "（）", Weight: 28, Ascii: "()")),
            Row(
                new VirtualKeyboardKey("符号", KeyboardKeyAction.SwitchLayout, nameof(VirtualKeyboardLayout.Symbols), 30),
                new VirtualKeyboardKey("中文·英", KeyboardKeyAction.SwitchLanguage, Weight: 35),
                new VirtualKeyboardKey("空格", KeyboardKeyAction.Space, Weight: 27),
                new VirtualKeyboardKey(".!12", KeyboardKeyAction.SwitchLayout, nameof(VirtualKeyboardLayout.Numbers), 26),
                Spacer(20),
                new VirtualKeyboardKey("回车", KeyboardKeyAction.Enter, Weight: 28)),
        };

        return new VirtualKeyboardPage(VirtualKeyboardLayout.Strokes, "五笔画", rows);
    }

    // 默认参数的键盘页都是不可变 record：布局规划 / 尺寸自适应每帧都会读取它们，
    // 缓存后不再反复创建 37+ 个键对象与多行 List（拖动缩放时的 GC 抖动来源）。
    // 声明位于上述共享静态键之后，保证静态初始化顺序正确。
    private static readonly VirtualKeyboardPage DefaultLettersPage = BuildLettersCore(false, null, false);
    private static readonly VirtualKeyboardPage DefaultNineKeyPage = BuildNineKeyCore();
    private static readonly VirtualKeyboardPage DefaultNumbersPage = BuildNumbersCore("返回");
    private static readonly VirtualKeyboardPage DefaultStrokesPage = BuildStrokesCore();
    private static readonly VirtualKeyboardPage DefaultSymbolsPage = BuildSymbolsCore(0, 0, "返回", "Letters", false);

    /// <summary>
    /// 标点 / 符号面板：一个分类的全部符号铺成 6 列 × N 行，放在垂直滚动区里连续滚动
    /// （触摸上下滑动可在任意一行停住，而不是翻页）；底部固定 1 行 6 个功能键。
    /// 顶部分类由 <paramref name="categoryIndex"/> 决定，点分类才切换分组。
    /// </summary>
    public static VirtualKeyboardPage BuildSymbols(
        int categoryIndex,
        int symbolPageIndex = 0,
        string returnLabel = "返回",
        string returnTarget = "Letters",
        bool english = false)
        => categoryIndex == 0 && symbolPageIndex == 0 && returnLabel == "返回" && !english
            ? DefaultSymbolsPage
            : BuildSymbolsCore(categoryIndex, symbolPageIndex, returnLabel, returnTarget, english);

    private static VirtualKeyboardPage BuildSymbolsCore(
        int categoryIndex,
        int symbolPageIndex,
        string returnLabel,
        string returnTarget,
        bool english)
    {
        var category = NmCompat.Clamp(categoryIndex, 0, SymbolPageCount - 1);
        // 英文模式的「常用符号」分类用西文半角符号表；其余分类保持原样。
        var useEnglishCommon = english && category == 0;
        var pageCount = useEnglishCommon
            ? SymbolCatalog.EnglishCommonSymbols.Length
            : SymbolCatalog.PageCountOf(category);
        var page = NmCompat.Clamp(symbolPageIndex, 0, pageCount - 1);
        // 固定 4 行 × 6 列分页：一页 24 个符号，◀▶ 一次翻一页（4 行）。
        var symbols = useEnglishCommon
            ? SymbolCatalog.EnglishCommonSymbols[page]
            : SymbolCatalog.PageOf(category, page);
        var rows = new List<VirtualKeyRow>();

        // 4 行 × 6 列，空位用占位键补齐（保持列宽一致）。
        const int symbolRows = 4;
        const int columnCount = 6;
        for (var row = 0; row < symbolRows; row++)
        {
            var keys = new List<VirtualKeyboardKey>(columnCount);
            for (var column = 0; column < columnCount; column++)
            {
                var symbol = symbols[(row * columnCount) + column];
                if (string.IsNullOrEmpty(symbol))
                {
                    keys.Add(Spacer(10));
                    continue;
                }
                // 符号页是显式选择，所见即所得：英文常用符号表里的半角符号直接原样上屏。
                keys.Add(new VirtualKeyboardKey(symbol, KeyboardKeyAction.Text, symbol, Ascii: symbol));
            }
            rows.Add(Row(keys.ToArray()));
        }

        // 功能键行与网格同列宽：6 个键各占 1 列，固定在滚动区下方不随符号滚动。
        rows.Add(Row(
            new VirtualKeyboardKey("◀", KeyboardKeyAction.PagePrevious),
            new VirtualKeyboardKey("▶", KeyboardKeyAction.PageNext),
            new VirtualKeyboardKey("空格", KeyboardKeyAction.Space),
            new VirtualKeyboardKey("⌫", KeyboardKeyAction.Backspace),
            // 返回不再写死某个面：由 ViewModel 记住进入数字/符号前的面并精确还原。
            new VirtualKeyboardKey(returnLabel, KeyboardKeyAction.SwitchLayout, "Return"),
            new VirtualKeyboardKey("123", KeyboardKeyAction.SwitchLayout, nameof(VirtualKeyboardLayout.Numbers))));

        return new VirtualKeyboardPage(
            VirtualKeyboardLayout.Symbols,
            SymbolCatalog.Titles[category],
            rows,
            $"{page + 1}/{pageCount}");
    }

    /// <summary>某个分类第 1 页的符号（兼容旧的按分类取页调用）。</summary>
    public static IReadOnlyList<string> SymbolsOf(int categoryIndex)
        => SymbolsOf(categoryIndex, 0);

    /// <summary>某个分类、某一组内页码的符号（便于测试与预览）。</summary>
    public static IReadOnlyList<string> SymbolsOf(int categoryIndex, int symbolPageIndex)
    {
        var category = NmCompat.Clamp(categoryIndex, 0, SymbolPageCount - 1);
        return SymbolCatalog.PageOf(category, symbolPageIndex);
    }

    /// <summary>符号面板的全部分类名称（顺序与页码一致，供顶部分类导航使用）。</summary>
    public static IReadOnlyList<string> SymbolCategoryTitles => SymbolCatalog.Titles;

    /// <summary>键盘窗口默认 / 最小 / 最大可用宽度（DIP）：窗口宽度夹在这个区间内自适应。</summary>
    public const double DefaultPanelWidth = 560;

    public const double MinimumPanelWidth = 480;

    public const double MaximumPanelWidth = 980;

    /// <summary>
    /// 面板高度下限（DIP）：240 实测会导致键盘按键显示不全，按用户实测结果回退到 320。
    /// 顶栏 50 + 候选条 64 + 外框 22 的固定行约 136，剩余内容区在 320 时按键可完整显示。
    /// 设置窗口与拖拽缩放共用这条下限。
    /// </summary>
    public const double MinimumPanelHeight = 320;

    /// <summary>面板默认高度（DIP）：保留原 380，只有用户主动拉低时才低于它。</summary>
    public const double DefaultPanelHeight = 380;

    public const double MaximumPanelHeight = 1080;

    /// <summary>键高基准列数：键高永远按“一行 10 个标准键”换算，与各面的实际列数无关。</summary>
    /// <remarks>
    /// 这一条是五面同高的关键：9 键面只有 4~5 列、标点面 6 列，如果按各自列数换算键宽再当键高，
    /// 切面时键盘会变高变矮。所以键宽按各面权重分（可以很宽），键高统一用 10 列基准。
    /// </remarks>
    public const int KeyHeightReferenceColumns = 10;

    /// <summary>键高上下限：低于 40 会破坏触屏命中区，高于 76 在超大屏上会变成“巨型键”。</summary>
    public const double MinimumKeySize = MinimumTouchTarget;

    public const double MaximumKeySize = 76;

    /// <summary>四档尺寸不再是固定像素，而是自适应键高的缩放基准（手动微调）。</summary>
    public static double TierScale(KeyboardKeySize size) => size switch
    {
        KeyboardKeySize.Small => 0.9,
        KeyboardKeySize.Large => 1.1,
        KeyboardKeySize.ExtraLarge => 1.22,
        _ => 1.0,
    };

    /// <summary>
    /// 一次自适应几何计算的结果：视图渲染与窗口高度规划共用它，避免两处各算一套。
    /// <paramref name="Unit"/> 是“1 个权重单位”的像素数，<paramref name="ContentWidth"/> 是行内容总宽
    /// （小于可用宽度说明窄面板触发了横向滚动）。
    /// </summary>
    public readonly record struct KeyboardMetrics(
        double KeySize,
        double Gap,
        double Padding,
        double Unit,
        double ContentWidth,
        int RowCount,
        double PanelHeight,
        // 顶部内边距：贴合面板时可单独收窄，把候选栏下方的空白让给按键；
        // 0 表示与 Padding 一致（兼容不带目标高度的既有调用与单测）。
        double TopPadding = 0,
        // 底部内边距：贴合面板时与 TopPadding 对称，消除末排下方多余的空白；
        // 0 表示与 Padding 一致（兼容不带目标高度的既有调用与单测）。
        double BottomPadding = 0);

    /// <summary>
    /// 按面板宽度算一次键盘几何（唯一计算路径）。
    /// <list type="number">
    /// <item>键高：<c>(面板宽 / 10 − 间距) × 档位缩放</c>，夹在 40..76；</item>
    /// <item>间距 / 边距：按同一基准宽度的 10% 取整，随面板等比放大（4..9 / 4..8）；</item>
    /// <item>键宽：<c>可用宽度 / 该面每行权重</c>，单键不足 40 时改为横向滚动；</item>
    /// <item>面板高度：<c>行数 × 键高 + (行数−1) × 间距 + 2 × 边距</c>。</item>
    /// </list>
    /// </summary>
    public static KeyboardMetrics Measure(
        VirtualKeyboardPage page,
        double panelWidth,
        KeyboardKeySize size = KeyboardKeySize.Medium,
        double targetPanelHeight = 0)
    {
        NmCompat.ThrowIfNull(page);

        // 整块等比缩放：先扣掉随面板缩放的留白，再按本面“单位总和”均分；
        // 键宽 / 字号 / 内边距由面板宽度等比推导，不会出现横向滚动。
        var width = Math.Max(1, panelWidth);
        var padding = NmCompat.Clamp(Math.Round(width * 0.014), 4, 10);

        // 符号页固定 4 行符号 + 1 行功能键 = 5 行，与字母页同高；
        // 小面板下统一压缩键高把 5 行放全，不滚动、不裁切。
        var rows = Math.Max(1, page.Rows.Count);

        // 贴合面板时左右略微收紧、行距压缩，省下的空间让给按键。
        // 键盘框本身的高度、位置与候选栏下方 10 DIP 呼吸区全部保留不动，
        // 只重分配框内上下留白：因键帽自带底边阴影预留，顶部 padding 需比底部多
        // 抵消值，才能让「框顶→首排」与「末排→框底」视觉间距接近、下方略宽 1px。
        // 贴图皮肤（藕粉柔）走视图层 usesImageCap 路径、四周强制 1px，不受此分配影响。
        // 仅 targetPanelHeight > 0（真实面板布局）时启用；未指定目标高度的既有调用与单测
        // 仍走完全对称的旧几何，断言不受影响。
        var topPadding = padding;
        var bottomPadding = 0d; // 0 = 与 Padding 一致（兼容旧调用）
        var gap = NmCompat.Clamp(Math.Round(width * 0.009), 3, 8);
        if (targetPanelHeight > 0)
        {
            var basePad = NmCompat.Clamp(Math.Round(padding * 0.22), 2, 3);
            // 非贴图键帽自带 3 DIP 底边阴影预留（SkinKeyFaceMargin 底部值），
            // 视觉下方间距 = bottomPadding + 3、视觉上方 = topPadding。
            // 取 top = bottom + 2 → 视觉上 4 / 下 5、下方恰大 1px（用户确认的容差）。
            // 之前把 padding 差值直接当视觉差值，方向搞反，导致上下忽大忽小。
            bottomPadding = basePad;
            topPadding = basePad + 2;
            padding = NmCompat.Clamp(Math.Round(padding * 0.65), 4, 7);
            gap = NmCompat.Clamp(Math.Round(width * 0.005), 3, 4);
        }

        var effectiveBottom = bottomPadding > 0 ? bottomPadding : padding;
        var available = Math.Max(1, width - (padding * 2));

        var units = Math.Max(1, PageUnits(page));
        var unit = available / units;

        // 键高：面板高度拉伸时按“目标高度 − 上下边距 − 行间距”反推，让按键纵向贴合面板
        // （此时不设 76 上限，否则面板拉高到一定程度后窗口就不再增长、下方留白）；
        // 未指定目标高度（默认 0，兼容既有调用与单测）时仍只按宽度等比推导并夹在 40..76。
        double keyHeight;
        if (targetPanelHeight > 0)
        {
            var heightForKeys = targetPanelHeight - (topPadding + effectiveBottom) - ((rows - 1) * gap);
            // 符号页固定 4 行符号 + 1 行功能键，最小面板（480×320）下要放全 5 行，
            // 允许键高压到触屏下限以下（26），否则 5×40 会超出面板被裁切。
            // 其它面仍守住 40 的触屏命中下限。
            var minKey = page.Layout == VirtualKeyboardLayout.Symbols ? 26 : MinimumKeySize;
            keyHeight = Math.Max(minKey, Math.Round(heightForKeys / rows, 1));
        }
        else
        {
            // 参考图 800 宽时键高 55：0.069 × 800 ≈ 55；560 宽时压到下限 40。
            keyHeight = NmCompat.Clamp(
                Math.Round(width * 0.069 * TierScale(size), 1),
                MinimumKeySize,
                MaximumKeySize);
        }

        var panelHeight = (rows * keyHeight) + ((rows - 1) * gap) + (topPadding + effectiveBottom);

        return new KeyboardMetrics(keyHeight, gap, padding, unit, available, rows, panelHeight, topPadding, bottomPadding);
    }

    /// <summary>整块键盘的高度（DIP）。所有面都是 5 行且共用同一键高，因此高度相同。</summary>
    public static double PanelHeight(
        VirtualKeyboardPage page,
        double panelWidth = DefaultPanelWidth,
        KeyboardKeySize size = KeyboardKeySize.Medium,
        double targetPanelHeight = 0)
        => Measure(page, panelWidth, size, targetPanelHeight).PanelHeight;

    /// <summary>
    /// 按键主标签字号：按实际键高换算（约 0.33 倍，参考图 63 DIP 键高配 20 DIP 字），
    /// 不再跟档位走，保证窗口放大时字一起放大。
    /// </summary>
    public static double LabelFontSize(double keySize)
        // 下限从固定 13 降到 10：窄面板 / 小键帽时让字号随键高平滑缩小，
        // 避免两行标签（笔画的「一/横」等）挤在键帽里被裁切。宽面板仍是 0.33 倍、上限 26。
        => NmCompat.Clamp(Math.Round(keySize * 0.33, 1), 10, 26);

    /// <summary>按键副标签（T9 的 abc、笔画的横竖撇点折、通配 / 词组）字号。</summary>
    public static double SecondaryFontSize(double keySize)
        // 下限 10：中文字体在 7~8px 时笔画 hinting 会互相粘连、双字（如「通配」）
        // 看起来像上下堆叠。与主标签同保底 10px，宽面板仍按 0.72 倍平滑放大。
        => NmCompat.Clamp(Math.Round(LabelFontSize(keySize) * 0.72, 1), 10, 20);

    /// <summary>键帽内容内边距，同样按键高等比取整。</summary>
    public static double KeyPadding(double keySize) => NmCompat.Clamp(Math.Round(keySize * 0.07), 2, 6);

    /// <summary>档位中文名，用于状态栏与工具栏提示。</summary>
    public static string SizeLabel(KeyboardKeySize size) => size switch
    {
        KeyboardKeySize.Small => "小",
        KeyboardKeySize.Large => "大",
        KeyboardKeySize.ExtraLarge => "特大",
        _ => "中",
    };

    /// <summary>档位步进（工具栏 A- / A+ 用），夹在 小..特大 之间。</summary>
    public static KeyboardKeySize StepSize(KeyboardKeySize size, int delta)
    {
        var value = NmCompat.Clamp(
            (int)size + delta,
            (int)KeyboardKeySize.Small,
            (int)KeyboardKeySize.ExtraLarge);
        return (KeyboardKeySize)value;
    }

    private static VirtualKeyboardKey Digit(string label, int weight = UnitWeight)
        => new(label, KeyboardKeyAction.Digit, label, Weight: weight, VirtualKey: 0x30 + (label[0] - '0'));

    /// <summary>纯占位：不渲染、不可点，只负责把功能列推到参考图的位置。</summary>
    private static VirtualKeyboardKey Spacer(int weight)
        => new(string.Empty, KeyboardKeyAction.Spacer, Weight: weight);

    /// <summary>标点键：中文模式输出全角 <see cref="VirtualKeyboardKey.Text"/>，英文模式输出半角 <see cref="VirtualKeyboardKey.Ascii"/>。</summary>
    /// <param name="weight">宽度权重：字母面底行的 ，。 是标准键宽，笔画面 / 数字面的标点用 <see cref="WideKeyWeight"/>。</param>
    private static VirtualKeyboardKey Punctuation(string label, int weight = UnitWeight)
        => new(
            label,
            KeyboardKeyAction.Text,
            label,
            Weight: weight,
            Ascii: AsciiPunctuation.TryGetValue(label, out var ascii) ? ascii : label);

    private static VirtualKeyboardKey Letter(char letter, bool shift)
    {
        var upper = char.ToUpperInvariant(letter);
        return new VirtualKeyboardKey(
            (shift ? upper : letter).ToString(),
            KeyboardKeyAction.Letter,
            (shift ? upper : letter).ToString(),
            VirtualKey: 0x41 + (upper - 'A'));
    }

    private static VirtualKeyRow LetterRow(string letters, bool shift)
        => Row(letters.Select(letter => Letter(letter, shift)).ToArray());

    private static VirtualKeyboardKey T9Key(string digit, string letters, int weight = UnitWeight)
        => new(letters, KeyboardKeyAction.Digit, digit, Weight: weight, VirtualKey: 0x30 + (digit[0] - '0'));

    /// <summary>五笔画键：大字形 + 小字笔画名，虚拟键码复用 1..5（现有编码管线）。</summary>
    private static VirtualKeyboardKey Stroke(string glyph, string name, int virtualKey, int weight = StrokeKeyWeight)
        => new(glyph, KeyboardKeyAction.Digit, ((char)virtualKey).ToString(), Weight: weight, VirtualKey: virtualKey, SecondaryLabel: name);

    private static VirtualKeyRow Row(params VirtualKeyboardKey[] keys) => new(keys);

    private static VirtualKeyRow Row(double indent, params VirtualKeyboardKey[] keys) => new(keys, indent);

    /// <summary>一行的横向总权重（含行首错位），1 个标准键宽 = <see cref="UnitWeight"/> 个单位。</summary>
    public static double RowUnits(VirtualKeyRow row)
    {
        NmCompat.ThrowIfNull(row);

        var total = row.Indent * UnitWeight;
        foreach (var key in row.Keys)
        {
            total += Math.Max(1, key.Weight);
        }

        return total;
    }

    /// <summary>
    /// 整页的横向总权重：取最宽的一行。视图层用它把“权重”换算成统一的键宽，
    /// 这样所有行的列宽完全一致，错位也是真实像素错位（而不是各自拉伸）。
    /// </summary>
    public static double PageUnits(VirtualKeyboardPage page)
    {
        NmCompat.ThrowIfNull(page);

        var max = 0d;
        foreach (var row in page.Rows)
        {
            max = Math.Max(max, RowUnits(row));
        }

        return max;
    }
}
