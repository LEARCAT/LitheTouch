using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using HandwritingIme.App.Services;
using HandwritingIme.App.ViewModels;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Views;

/// <summary>
/// 触屏虚拟键盘。按键命中区不小于 40 DIP，支持长按连续删除；
/// 键盘只负责收集按键语义，编码 / 候选 / 上屏全部交给 <see cref="PadViewModel"/> 的现有管线。
/// 按键一律 Focusable=False，配合手写板的 WS_EX_NOACTIVATE，不会抢目标窗口焦点。
/// </summary>
public partial class VirtualKeyboard : UserControl
{
    private PadViewModel? _viewModel;
    private int _symbolCategory;
    private int _symbolSubPage;
    private bool _shift;

    // 符号键字体：Win7 没有 "Microsoft YaHei UI"，显式补上 Win7 自带的 "Microsoft YaHei"，
    // 让全角标点 / 符号直接命中字体里的字形，不再依赖随系统版本差异很大的回退字体链。
    // Win8+ 仍优先命中 "Microsoft YaHei UI"，外观与此前一致。
    private static readonly FontFamily SymbolKeyFontFamily =
        new("Microsoft YaHei UI, Microsoft YaHei, Segoe UI Symbol, Segoe UI");

    // 表情 / 交通工具等 emoji 字形分两条来源：
    //  - Win8+ / Win10 / Win11 系统自带 Segoe UI Emoji，优先直接用系统字体；
    //    之前一律强制内嵌字体时，部分 Win10 机器反而解析不到字形显示成方块。
    //  - Win7 自带字体没有这些码位，用内嵌的 Noto Emoji（SIL OFL 1.1，静态实例化，
    //    随程序打包为 WPF 资源字体）兜底，避免键帽显示成方块。
    private static readonly FontFamily EmbeddedEmojiKeyFontFamily = new(
        new Uri("pack://application:,,,/HandwritingIme;component/"),
        "./Assets/Fonts/#Noto Emoji");

    private static readonly FontFamily SystemEmojiKeyFontFamily =
        new("Segoe UI Emoji, Segoe UI Symbol, Microsoft YaHei UI, Microsoft YaHei");

    private static readonly FontFamily EmojiKeyFontFamily = HasSystemEmojiFont()
        ? SystemEmojiKeyFontFamily
        : EmbeddedEmojiKeyFontFamily;

    /// <summary>系统是否自带 Segoe UI Emoji（Win8+ 通常都有；Win7 没有）。</summary>
    private static bool HasSystemEmojiFont()
    {
        try
        {
            var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            return File.Exists(Path.Combine(fonts, "seguiemj.ttf"));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 一帧键盘的渲染上下文：整块网格的字体 / 文案 / 高亮完全由它决定，
    /// 不再在逐键创建时读取实时 ViewModel。否则空闲预热在别的模式下构建的缓存网格
    /// 会带上错误的字号 / 语言键文案 / 激活态，首次切入该面时显示异常。
    /// </summary>
    private readonly record struct KeyRenderContext(
        PadKeyboardFace Face,
        bool IsEnglish,
        bool IsEnglishWordMode,
        bool IsLanguageToggleActive,
        string? LanguageToggleLabel);
    /// <summary>「英文·中」键双击判定：单击延迟到计时器到期执行，期间再次点击视为双击进单词模式。</summary>
    private readonly DispatcherTimer _languageDoubleClickTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(DoubleClickMs),
    };
    private bool _languageClickPending;

    public VirtualKeyboard()
    {
        InitializeComponent();
        _languageDoubleClickTimer.Tick += OnLanguageDoubleClickTick;
        Loaded += (_, _) =>
        {
            Rebuild();
            SchedulePrewarm();
        };
        SizeChanged += (_, e) =>
        {
            // 宽度或高度变化都要重建：面板拉伸时键宽随宽度、键高随高度自适应。
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 1
                || Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 1)
            {
                Rebuild();
                SchedulePrewarm();
            }
        };
    }

    public PadViewModel? ViewModel
    {
        get => _viewModel;
        set
        {
            if (ReferenceEquals(_viewModel, value))
            {
                return;
            }

            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            }

            _viewModel = value;

            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            }

            _prewarmPrepared = false;
            _prewarmScheduled = false;
            _prewarmEpoch++;
            _prewarmDelayTimer?.Stop();
            _prewarmQueue.Clear();
            Rebuild();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // PadHeight / CandidateBarRowHeight 不决定键帽内容（其引起的高度变化会通过
        // KeyboardTargetHeight 通知到本控件），不再触发整块键盘重建。
        // Shift 与符号分页只在真正切换键盘布局时重置，普通缩放/大小写切换不丢失状态。
        if (e.PropertyName is nameof(PadViewModel.InputMode)
            or nameof(PadViewModel.KeyboardFace)
            or nameof(PadViewModel.PinyinKeyboardLayout)
            or nameof(PadViewModel.KeyboardKeySize)
            or nameof(PadViewModel.ShowsKeyboard)
            or nameof(PadViewModel.KeyboardTargetHeight)
            or nameof(PadViewModel.IsEnglishWordMode)
            or nameof(PadViewModel.IsEnglishUpper)
            or nameof(PadViewModel.LanguageToggleLabel))
        {
            if (e.PropertyName is nameof(PadViewModel.InputMode)
                or nameof(PadViewModel.KeyboardFace)
                or nameof(PadViewModel.PinyinKeyboardLayout)
                or nameof(PadViewModel.ShowsKeyboard))
            {
                _symbolCategory = 0;
                _symbolSubPage = 0;
                _shift = false;
            }

            // 模式切换时取消「英文·中」单击延迟判定，避免 250ms 后幽灵切回拼音/英文。
            if (e.PropertyName == nameof(PadViewModel.InputMode))
            {
                CancelLanguageClickPending();
            }

            Rebuild();
        }
        else if (e.PropertyName == nameof(PadViewModel.SymbolPageIndex))
        {
            // 顶部分类导航切换：只换分类，组内页码随 ViewModel 归零，不重置 Shift。
            _symbolCategory = _viewModel?.SymbolPageIndex ?? 0;
            _symbolSubPage = _viewModel?.SymbolSubPageIndex ?? 0;
            Rebuild();
        }
        else if (e.PropertyName == nameof(PadViewModel.SymbolSubPageIndex))
        {
            // ◀▶ 只在当前分类内翻页，分类栏选中项保持不变。
            _symbolSubPage = _viewModel?.SymbolSubPageIndex ?? 0;
            Rebuild();
        }
    }

    /// <summary>同一 UI 帧内已有重建排队时不再重复入队。</summary>
    private bool _rebuildPending;

    /// <summary>空闲预热队列：提前把常用键盘面构建进缓存，切换页签直接命中缓存。</summary>
    private readonly Queue<VisualScenario> _prewarmQueue = new();
    private bool _prewarmScheduled;
    private bool _prewarmPrepared;
    private string? _prewarmLabel;
    private double _prewarmHeight;

    /// <summary>尺寸稳定后再预热：拖动面板或设置页宽高滑块时尺寸每帧都在变，
    /// 若每次都立刻清队重排预热，会在拖动间隙插进整块键盘离屏构建，拖动手感发涩。</summary>
    private DispatcherTimer? _prewarmDelayTimer;
    private const int PrewarmDelayMs = 260;

    /// <summary>预热队列代数：尺寸变化重置队列后，旧队列已排队的空闲回调直接作废。</summary>
    private int _prewarmEpoch;

    private sealed record VisualScenario(
        PadKeyboardFace Face,
        bool IsEnglish,
        bool IsEnglishWordMode,
        bool IsEnglishUpper,
        bool Shift,
        int SymbolCategory,
        int SymbolSubPage,
        string? LanguageToggleLabel,
        double TargetHeight);

    /// <summary>
    /// 已构建的键帽网格缓存：模式来回切换 / 尺寸变化引发重复 Rebuild 时直接复用，
    /// 不再反复创建 60+ Button/TextBlock；风格对象进入键，换肤后立即失效重建。
    /// </summary>
    private readonly Dictionary<KeyboardVisualKey, Grid> _gridCache = new();
    private readonly Queue<KeyboardVisualKey> _gridCacheOrder = new();
    private const int GridCacheLimit = 48;

    private readonly record struct KeyboardVisualKey(
        VirtualKeyboardLayout Layout,
        PadKeyboardFace Face,
        PinyinKeyboardLayoutMode PinyinLayout,
        bool IsEnglish,
        bool IsEnglishWordMode,
        bool IsEnglishUpper,
        string? LanguageToggleLabel,
        int SymbolCategory,
        int SymbolSubPage,
        bool Shift,
        KeyboardKeySize KeySize,
        double PanelWidth,
        double KeyHeight,
        double Gap,
        double ContentWidth,
        double Unit,
        int Units,
        bool UsesImageCap,
        Style KeyStyle,
        Style ModifierStyle,
        Style AccentStyle,
        Style EnterStyle,
        Style ActiveModifierStyle);

    /// <summary>
    /// 重建整块键盘（布局 / 档位 / Shift / 分页变化时调用）。
    /// 模式切换会连续改变 InputMode / KeyboardFace / ShowsKeyboard 并引起窗口尺寸变化，
    /// 若每次都同步重建 60 多个按钮会造成明显卡顿；这里合并到同一 UI 帧只重建一次，
    /// 在渲染前完成，最终键帽布局与外观完全一致。
    /// </summary>
    public void Rebuild()
    {
        // 同一 UI 帧内多次调用只重建一次；拉伸面板时每帧随宽高实时重排。
        if (_rebuildPending)
        {
            return;
        }

        _rebuildPending = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _rebuildPending = false;
            RebuildCore();
        }));
    }

    private void RebuildCore()
    {
        // 键盘被折叠（或手写模式）时不必构建按键。
        if (_viewModel is { ShowsKeyboard: false })
        {
            RowsHost.Children.Clear();
            return;
        }

        try
        {
            BuildRows();
        }
        catch (Exception ex)
        {
            // 键盘 XAML / 主题资源出问题时，失败范围只限于这块触屏键盘：
            // 手写、物理键盘、候选条都还可用，进程不退出。
            ErrorLog.AppendException("虚拟键盘渲染失败", ex);
            RowsHost.Children.Clear();
            RowsHost.Children.Add(new TextBlock
            {
                Text = "虚拟键盘加载失败，可继续使用手写或物理键盘（详情见 error.log）",
                Margin = new Thickness(6),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = System.Windows.Media.Brushes.Firebrick,
            });
        }
    }

    /// <summary>
    /// 空闲时逐个预热常用键盘面进缓存：切换页签时直接复用已建好的 60+ 按钮网格，
    /// 把「首次切到某模式要现搭一整块键盘」的耗时从点击路径移走。
    /// 每次只建一个面，避免启动 / 拉伸时产生单帧长任务。
    /// </summary>
    private void SchedulePrewarm()
    {
        if (!IsLoaded || _viewModel is null)
        {
            return;
        }

        var label = _viewModel.LanguageToggleLabel;
        var targetH = _viewModel.ContentAreaHeight;
        // 尺寸与标签都没变：说明这批缓存已经预热过或仍在排队，普通 Rebuild 不再重置队列重来一遍。
        if (_prewarmPrepared && label == _prewarmLabel && targetH.Equals(_prewarmHeight))
        {
            // 上次提前退出（例如窗口暂时不可见）留下的队列需要重新接上调度，避免长期停在中途。
            if (!_prewarmScheduled && _prewarmQueue.Count > 0)
            {
                _prewarmScheduled = true;
                var epoch = _prewarmEpoch;
                Dispatcher.BeginInvoke(new Action(() => PrewarmOne(epoch)), DispatcherPriority.ApplicationIdle);
            }

            return;
        }

        // 尺寸/标签变了：先停掉旧尺寸的预热队列，等 260ms 内不再变化再按新尺寸重建预热。
        // 拖动缩放时每帧尺寸都在变，这段时间完全不预热，避免拖动手感被打断。
        _prewarmPrepared = false;
        _prewarmQueue.Clear();
        _prewarmScheduled = false;
        _prewarmEpoch++;
        if (_prewarmDelayTimer is null)
        {
            _prewarmDelayTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(PrewarmDelayMs),
            };
            _prewarmDelayTimer.Tick += (_, _) =>
            {
                _prewarmDelayTimer!.Stop();
                PreparePrewarm();
            };
        }

        _prewarmDelayTimer.Stop();
        _prewarmDelayTimer.Start();
    }

    /// <summary>尺寸稳定后真正开始预热：按当前尺寸与语言标签排入 8 个常用场景。</summary>
    private void PreparePrewarm()
    {
        if (!IsLoaded || _viewModel is null)
        {
            return;
        }

        var label = _viewModel.LanguageToggleLabel;
        var targetH = _viewModel.ContentAreaHeight;
        if (_prewarmPrepared && label == _prewarmLabel && targetH.Equals(_prewarmHeight))
        {
            return;
        }

        _prewarmPrepared = true;
        _prewarmLabel = label;
        _prewarmHeight = targetH;
        _prewarmQueue.Clear();
        // 当前正在显示的组合不重复预热；其余常用态按点击概率排序。
        _prewarmQueue.Enqueue(new VisualScenario(PadKeyboardFace.Letters, false, false, false, false, 0, 0, label, targetH));
        _prewarmQueue.Enqueue(new VisualScenario(PadKeyboardFace.Letters, true, false, false, false, 0, 0, label, targetH));
        _prewarmQueue.Enqueue(new VisualScenario(PadKeyboardFace.Letters, true, false, true, false, 0, 0, label, targetH));
        _prewarmQueue.Enqueue(new VisualScenario(PadKeyboardFace.Letters, true, true, false, false, 0, 0, label, targetH));
        _prewarmQueue.Enqueue(new VisualScenario(PadKeyboardFace.Numbers, false, false, false, false, 0, 0, label, targetH));
        _prewarmQueue.Enqueue(new VisualScenario(PadKeyboardFace.Symbols, false, false, false, false, 0, 0, label, targetH));
        _prewarmQueue.Enqueue(new VisualScenario(PadKeyboardFace.NineKey, false, false, false, false, 0, 0, label, targetH));
        _prewarmQueue.Enqueue(new VisualScenario(PadKeyboardFace.Strokes, false, false, false, false, 0, 0, label, targetH));

        if (_prewarmScheduled)
        {
            return;
        }

        _prewarmScheduled = true;
        var epoch = _prewarmEpoch;
        Dispatcher.BeginInvoke(new Action(() => PrewarmOne(epoch)), DispatcherPriority.ApplicationIdle);
    }

    private void PrewarmOne(int epoch)
    {
        if (epoch != _prewarmEpoch)
        {
            // 旧尺寸留下的空闲回调：队列已被新尺寸重置，直接丢弃。
            return;
        }

        _prewarmScheduled = false;
        if (!IsLoaded || !IsVisible || _viewModel is null)
        {
            return;
        }

        if (_prewarmQueue.Count == 0)
        {
            return;
        }

        try
        {
            BuildRows(_prewarmQueue.Dequeue(), previewOnly: true);
        }
        catch (Exception ex)
        {
            ErrorLog.AppendException("预热键盘缓存失败", ex);
        }

        if (_prewarmQueue.Count > 0 && epoch == _prewarmEpoch)
        {
            _prewarmScheduled = true;
            Dispatcher.BeginInvoke(new Action(() => PrewarmOne(epoch)), DispatcherPriority.ApplicationIdle);
        }
    }

    private void BuildRows(VisualScenario? scenario = null, bool previewOnly = false)
    {
        var face = scenario?.Face ?? _viewModel?.KeyboardFace ?? PadKeyboardFace.Letters;
        var page = PageForFace(face, scenario);
        var keySize = _viewModel?.KeyboardKeySize ?? KeyboardKeySize.Medium;
        var targetHeight = scenario?.TargetHeight ?? _viewModel?.KeyboardTargetHeight ?? 0;
        var isEnglish = scenario?.IsEnglish ?? _viewModel?.IsEnglishMode == true;
        var isEnglishWordMode = scenario?.IsEnglishWordMode ?? _viewModel?.IsEnglishWordMode == true;
        var isEnglishUpper = scenario?.IsEnglishUpper ?? _viewModel?.IsEnglishUpper == true;
        var shift = scenario?.Shift ?? _shift;
        var symbolCategory = scenario?.SymbolCategory ?? _symbolCategory;
        var symbolSubPage = scenario?.SymbolSubPage ?? _symbolSubPage;

        // 唯一几何来源：键宽 / 间距 / 边距按当前面板宽度现算，键高由面板高度反推，
        // 和 PadLayoutPlanner 计算窗口高度时用的是同一个函数（含同一目标高度）。
        // 注意：Chrome 是带 1px BorderThickness 的 Border，RowsHost 放在它的内容区里，
        // 可用宽度必须再扣掉左右两条边框，否则按整宽算出来的网格会比内容区宽 2px，
        // 最右侧功能列（退格 / 重输 / 回车）被圆角裁掉、文字右半截丢失。
        var chromeBorder = Chrome.BorderThickness.Left + Chrome.BorderThickness.Right;
        var panelWidth = Math.Max(1, (ActualWidth > 1 ? ActualWidth : VirtualKeyboardLayouts.DefaultPanelWidth) - chromeBorder);
        var metrics = VirtualKeyboardLayouts.Measure(
            page,
            panelWidth,
            keySize,
            targetHeight);

        var keyHeight = metrics.KeySize;
        var gap = metrics.Gap;
        var padLeft = metrics.Padding;
        var padTop = metrics.TopPadding > 0 ? metrics.TopPadding : metrics.Padding;
        var padRight = metrics.Padding;
        // 贴合面板时底部与顶部对称（末排下方不再多留白）；旧调用 BottomPadding=0 时沿用 Padding。
        var padBottom = metrics.BottomPadding > 0 ? metrics.BottomPadding : metrics.Padding;
        var contentWidth = metrics.ContentWidth;
        var unit = metrics.Unit;

        // 贴图皮肤（键帽素材自带侧壁/描边、需铺满格子）：把间距与外边距都压到最小，
        // 让按键填满整块外框（四周只留 1px，配合边框与外框圆角）。老皮肤无此资源，
        // 沿用原几何、外观不变。所有键盘面（字母/9键/数字/符号/笔画）共用此路径。
        var usesImageCap = false;
        if (Application.Current is not null)
        {
            if (Application.Current.Resources.Contains("KeyCapImageBrush")) usesImageCap = true;
            foreach (var d in Application.Current.Resources.MergedDictionaries)
            {
                if (d.Contains("KeyCapImageBrush")) { usesImageCap = true; break; }
            }
        }
        if (usesImageCap)
        {
            const double skinPad = 1;
            gap = 1;
            padLeft = padRight = padTop = padBottom = skinPad;
            contentWidth = Math.Max(1, panelWidth - (padLeft + padRight));
            unit = contentWidth / Math.Max(1, (int)Math.Round(VirtualKeyboardLayouts.PageUnits(page)));

            // 纵向同样填满：用目标高度反推键高，把省下的外边距全部让给按键。
            // 符号页固定 4 行符号 + 1 行功能键 = 5 行，与字母页同高；
            // 小面板下允许压到 26 放全 5 行，其它面守 40 触屏下限。
            var targetH = targetHeight;
            if (targetH > 0)
            {
                var borderV = Chrome.BorderThickness.Top + Chrome.BorderThickness.Bottom;
                var isSymbols = page.Layout == VirtualKeyboardLayout.Symbols;
                var rowsNow = Math.Max(1, page.Rows.Count);
                var innerH = targetH - borderV - (padTop + padBottom);
                if (innerH > 0)
                {
                    var minKey = isSymbols ? 26 : VirtualKeyboardLayouts.MinimumKeySize;
                    keyHeight = Math.Max(minKey, (innerH - ((rowsNow - 1) * gap)) / rowsNow);
                }
            }
        }

        if (!previewOnly)
        {
            Chrome.Padding = new Thickness(padLeft, padTop, padRight, padBottom);
            // 行宽严格等于可用宽度：不再有“内容比面板宽”的情况，因此不需要滚动兜底。
            RowsHost.Width = contentWidth;
        }

        // 整块键盘共用同一键高：字号 / 内边距 / 图标尺寸 / 按键样式只依赖键高，
        // 每帧只算一次、由所有按键共享，避免 60+ 颗键重复计算与反复 FindResource。
        var spec = new KeyRenderSpec(this, keyHeight, usesImageCap);
        var context = new KeyRenderContext(
            face,
            isEnglish,
            isEnglishWordMode,
            scenario is null ? _viewModel?.IsLanguageToggleActive == true : isEnglish && isEnglishWordMode,
            scenario?.LanguageToggleLabel ?? _viewModel?.LanguageToggleLabel);

        var rows = page.Rows.Count;
        var units = Math.Max(1, (int)Math.Round(VirtualKeyboardLayouts.PageUnits(page)));

        var cacheKey = new KeyboardVisualKey(
            page.Layout,
            face,
            _viewModel?.PinyinKeyboardLayout ?? PinyinKeyboardLayoutMode.Qwerty26,
            isEnglish,
            isEnglishWordMode,
            isEnglishUpper,
            scenario?.LanguageToggleLabel ?? _viewModel?.LanguageToggleLabel,
            symbolCategory,
            symbolSubPage,
            shift,
            keySize,
            panelWidth,
            keyHeight,
            gap,
            contentWidth,
            unit,
            units,
            usesImageCap,
            spec.KeyStyle,
            spec.ModifierStyle,
            spec.AccentStyle,
            spec.EnterStyle,
            spec.ActiveModifierStyle);

        if (!_gridCache.TryGetValue(cacheKey, out var grid))
        {
            // 缓存上限：按加入顺序淘汰最旧的一项，而不是整表清空。
            // 拖动缩放时每帧尺寸都在变，全清会把预热好的常用面一并丢掉、下一轮又全部重建。
            while (_gridCache.Count >= GridCacheLimit && _gridCacheOrder.Count > 0)
            {
                _gridCache.Remove(_gridCacheOrder.Dequeue());
            }

            // 符号页固定 4 行符号 + 1 行功能键，整块布局与其它面一致：不滚动、不裁切，
            // ◀▶ 一次翻一页（4 行），小面板下压缩键高放全。触摸上下滑动按页翻，不再有半截按键。
            grid = BuildGridWindow(page, 0, rows, keyHeight, gap, contentWidth, unit, units, spec, context);
            _gridCache[cacheKey] = grid;
            _gridCacheOrder.Enqueue(cacheKey);
        }

        if (previewOnly)
        {
            return;
        }

        // 命中缓存且同一网格已在可视树上时，不做 Clear + Add：
        // 反复摘下再挂回会让 WPF 重新 Measure/Arrange 整块 60+ 按键（实测约 4.4ms/次）。
        if (RowsHost.Children.Count != 1 || !ReferenceEquals(RowsHost.Children[0], grid))
        {
            RowsHost.Children.Clear();
            RowsHost.Children.Add(grid);
            // 重新挂载的缓存网格 / 刚建好的网格强制重绘一次，避免 Win7 分层窗口首帧残留方块。
            grid.InvalidateVisual();
        }
    }

    /// <summary>
    /// 把 page 中 [rowStart, rowStart+rowCount) 这一段行排成一个 Grid（1 权重单位 = 1 列），
    /// 保留列宽比例与跨行键 / 竖排小格。符号页用它分别构建「符号滚动区」与「固定功能键行」。
    /// </summary>
    private Grid BuildGridWindow(
        VirtualKeyboardPage page, int rowStart, int rowCount,
        double keyHeight, double gap, double contentWidth, double unit, int units, KeyRenderSpec spec,
        KeyRenderContext context)
    {
        // 每行的起始列：本行 Indent + 从更早行开始、位于其最左侧（起始列为 0）、
        // 且 RowSpan 跨到本行的键宽度。参考图笔画面 / 九键面最左的「，。！？」竖排 Stack
        // 跨 3 行，下面两行必须从它右侧开始；否则第 1、2 行的键会盖上去把 Stack 裁成残缺白框。
        var rowStartColumns = new int[rowCount];
        for (var r = 0; r < rowCount; r++)
        {
            var start = (int)Math.Round(page.Rows[rowStart + r].Indent * VirtualKeyboardLayouts.UnitWeight);
            for (var prior = 0; prior < r; prior++)
            {
                var priorCursor = rowStartColumns[prior];
                foreach (var priorKey in page.Rows[rowStart + prior].Keys)
                {
                    var priorWeight = Math.Max(1, priorKey.Weight);
                    if (priorCursor == 0 && prior + Math.Max(1, priorKey.RowSpan) > r)
                    {
                        start += priorWeight;
                    }

                    priorCursor += priorWeight;
                }
            }

            rowStartColumns[r] = start;
        }

        var grid = new Grid
        {
            Width = contentWidth,
            Height = (rowCount * keyHeight) + ((rowCount - 1) * gap),
        };

        for (var row = 0; row < rowCount; row++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(keyHeight) });
        }

        // 列宽用 Star 均分而非固定像素：避免取整误差累积导致最右功能列被圆角裁掉。
        for (var column = 0; column < units; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        for (var rowIndex = 0; rowIndex < rowCount; rowIndex++)
        {
            var row = page.Rows[rowStart + rowIndex];
            var cursor = rowStartColumns[rowIndex];

            foreach (var key in row.Keys)
            {
                var weight = Math.Max(1, key.Weight);
                var span = Math.Max(1, Math.Min(units - cursor, weight));

                // 占位键只推进游标，不生成任何元素。
                if (key.Action == KeyboardKeyAction.Spacer)
                {
                    cursor += weight;
                    continue;
                }

                var keyWidth = (span * unit) - gap;
                var element = key.IsStack
                    ? BuildStack(key, keyWidth, keyHeight, gap, spec, context)
                    : CreateButton(key, keyWidth, keyHeight, spec, context);

                Grid.SetRow(element, rowIndex);
                Grid.SetRowSpan(element, Math.Max(1, Math.Min(key.RowSpan, rowCount - rowIndex)));
                Grid.SetColumn(element, cursor);
                Grid.SetColumnSpan(element, span);

                if (element is FrameworkElement fe)
                {
                    var bottom = rowIndex + Math.Max(1, key.RowSpan) >= rowCount ? 0 : gap;
                    fe.Margin = new Thickness(gap / 2, 0, gap / 2, bottom);
                }

                grid.Children.Add(element);
                cursor += weight;
            }
        }

        return grid;
    }

    /// <summary>竖排小格（参考图笔画面的 ，。！？ 列）：一个格子内上下堆叠多个可点小键。</summary>
    private FrameworkElement BuildStack(VirtualKeyboardKey key, double keyWidth, double keyHeight, double gap, KeyRenderSpec spec, KeyRenderContext context)
    {
        var stack = key.Stack!;
        var cells = new Grid();
        for (var i = 0; i < stack.Count; i++)
        {
            cells.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        }

        for (var i = 0; i < stack.Count; i++)
        {
            var button = CreateButton(stack[i], keyWidth, keyHeight, spec, context, compact: true);
            Grid.SetRow(button, i);
            button.Margin = new Thickness(0, 0, 0, i == stack.Count - 1 ? 0 : 2);
            cells.Children.Add(button);
        }

        return cells;
    }

    private VirtualKeyboardPage CurrentPage() => PageForFace(
        _viewModel?.KeyboardFace ?? PadKeyboardFace.Letters, null);

    private VirtualKeyboardPage PageForFace(PadKeyboardFace face, VisualScenario? scenario)
    {
        var symbolCategory = scenario?.SymbolCategory ?? _symbolCategory;
        var symbolSubPage = scenario?.SymbolSubPage ?? _symbolSubPage;
        var isEnglish = scenario?.IsEnglish ?? _viewModel?.IsEnglishMode == true;
        var isEnglishWordMode = scenario?.IsEnglishWordMode ?? _viewModel?.IsEnglishWordMode == true;
        var isEnglishUpper = scenario?.IsEnglishUpper ?? _viewModel?.IsEnglishUpper == true;
        var shift = scenario?.Shift ?? _shift;

        // 数字 / 符号面板统一显示「返回」；目标面由 ViewModel 记住进入前的状态并还原。
        switch (face)
        {
            case PadKeyboardFace.Numbers:
                return VirtualKeyboardLayouts.BuildNumbers("返回");
            case PadKeyboardFace.Symbols:
                return VirtualKeyboardLayouts.BuildSymbols(
                    symbolCategory, symbolSubPage, "返回",
                    english: isEnglish);
            case PadKeyboardFace.NineKey:
                return VirtualKeyboardLayouts.BuildNineKey();
            case PadKeyboardFace.Strokes:
                return VirtualKeyboardLayouts.BuildStrokes();
            default:
                // 英文面用同一个 QWERTY 布局，但功能键改为「字母 / 单词」切换；
                // 拼音面保持「分词」，各键皮肤都走同一套布局与高亮样式。
                return VirtualKeyboardLayouts.BuildLetters(
                    shift,
                    isEnglish ? isEnglishWordMode : null,
                    isEnglish && isEnglishUpper);
        }
    }

    private ButtonBase CreateButton(VirtualKeyboardKey key, double keyWidth, double keyHeight, KeyRenderSpec spec, KeyRenderContext context, bool compact = false)
    {
        // 所有「功能语义」键统一走 ModifierKeyStyle：分词 / 中英 / 符号切换 / 翻页 /
        // 通配符 / 重写等，保证在每套皮肤里都比普通字母键深一档，且前景色随皮肤适配。
        var isModifier = key.Action is KeyboardKeyAction.Shift
            or KeyboardKeyAction.SwitchLanguage
            or KeyboardKeyAction.SwitchLayout
            or KeyboardKeyAction.Segment
            or KeyboardKeyAction.ClearCode
            or KeyboardKeyAction.Wildcard
            or KeyboardKeyAction.GroupWord
            or KeyboardKeyAction.WordModeToggle
            or KeyboardKeyAction.PagePrevious
            or KeyboardKeyAction.PageNext;

        // 参考图里空格与字母键同为浅色键帽；退格是编辑键，回车独立配色（黄/蓝/青），模式键再深一档。
        // 样式对象在每帧的 KeyRenderSpec 里查一次并缓存，这里只按 key 取，不再逐键 FindResource。
        var style = key.Action switch
        {
            KeyboardKeyAction.Enter => spec.EnterStyle,
            KeyboardKeyAction.Backspace => spec.AccentStyle,
            // 「单词」模式激活时，高亮底行「英文·中 → 单词模式」键（用户要求变色）。
            KeyboardKeyAction.SwitchLanguage when context.IsLanguageToggleActive => spec.ActiveModifierStyle,
            _ when isModifier => spec.ModifierStyle,
            _ => spec.KeyStyle,
        };

        ButtonBase button;
        if (key.Action == KeyboardKeyAction.Backspace)
        {
            // 长按连续删除：RepeatButton 自带延迟 + 重复间隔，无需自定义计时器。
            var repeat = new RepeatButton
            {
                Delay = 350,
                Interval = 55,
                IsTabStop = false,
            };
            repeat.Click += OnKeyButtonClick;
            button = repeat;
        }
        else
        {
            var normal = new Button { IsTabStop = false };
            normal.Click += OnKeyButtonClick;
            button = normal;
        }

        // 符号键保持与字母 / 数字键同一套字体与同一渲染模式（Ideal + Microsoft YaHei UI），
        // 只把字号放大一档让标点更醒目；不再用 Display 模式，否则符号会呈现为另一套
        // 点阵字形，跟其它文字数字的字体明显不同。两种基准字号都在 spec 里按键高算过一次。
        var isSymbolKey = context.Face == PadKeyboardFace.Symbols
            && key.Action == KeyboardKeyAction.Text;
        var labelFontSize = isSymbolKey ? spec.SymbolFontSize : spec.LabelFontSize;

        // 功能键与字母键统一字号（差异交给背景色，不靠缩小文字）；
        // 长标签再由 FitFontSize 按实际键宽收缩，保证不裁字。
        var textFontSize = labelFontSize;
        var padding = spec.Padding;
        // 字太大时缩字号，而不是让文字溢出键帽。
        textFontSize = FitFontSize(key.Label, textFontSize, keyWidth - (padding * 2), keyHeight);

        button.Tag = key;
        button.Style = style;

        // 通配键沿用 ModifierKeyStyle 的 DynamicResource 前景色：不同键盘风格
        // （深色 / 浅色 / 彩色）各自给出可读的配色，不再硬编码白色。

        // 键宽 / 键高完全由 Measure 的等比结果决定，不再设置最小尺寸（否则会撑破面板）。
        button.MinWidth = 0;
        button.MinHeight = 0;
        button.FontSize = textFontSize;
        button.Padding = new Thickness(padding);
        button.Focusable = false;

        if (!string.IsNullOrEmpty(key.SecondaryLabel))
        {
            // 双行键（笔画「一/横」、T9「ABC」、通配等）：副标签保底 10px，
            // 并给两行明确行高 + 2px 间距，避免小键帽下贴死、中文在 7~8px 时
            // 笔画 hinting 粘连成一团（「通配」尤其明显）。
            var idealSecondaryFontSize = spec.SecondaryFontSize;
            var secondaryFontSize = Math.Max(10, FitFontSize(
                key.SecondaryLabel,
                idealSecondaryFontSize,
                keyWidth - (padding * 2),
                keyHeight * 0.4));
            var mainLineHeight = Math.Round(textFontSize * 1.15, 1);
            var secondaryLineHeight = Math.Round(secondaryFontSize * 1.15, 1);

            // 上下两行排不开理想字号（副标签被压到接近 10px 下限，"通配"等双字标签会
            // 糊成一团）或几何总高超过键帽可用高度时，改为符号 + 文字横向并排。
            // 横向后不再受上下分割的高度限制，把副标签放大到接近主字号更清晰。
            var stackedHeight = mainLineHeight + secondaryLineHeight + 2;
            var availableHeight = keyHeight - (padding * 2);
            var arrangeHorizontally = idealSecondaryFontSize <= 11 || stackedHeight > availableHeight;
            if (arrangeHorizontally)
            {
                secondaryFontSize = Math.Min(textFontSize, Math.Max(11, Math.Round(idealSecondaryFontSize * 1.15, 1)));
                secondaryLineHeight = Math.Round(secondaryFontSize * 1.15, 1);
            }

            var stack = new StackPanel
            {
                Orientation = arrangeHorizontally ? Orientation.Horizontal : Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var mainBlock = new TextBlock
            {
                Text = key.Label,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = textFontSize,
                LineHeight = mainLineHeight,
            };
            var secondaryBlock = new TextBlock
            {
                Text = key.SecondaryLabel,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = secondaryFontSize,
                LineHeight = secondaryLineHeight,
                // 副标签保持与键帽同一前景色，深浅由键盘风格决定。
                Opacity = 0.85,
            };
            if (arrangeHorizontally)
            {
                secondaryBlock.Margin = new Thickness(3, 0, 0, 0);
            }
            else
            {
                secondaryBlock.Margin = new Thickness(0, 2, 0, 0);
            }
            stack.Children.Add(mainBlock);
            stack.Children.Add(secondaryBlock);
            button.Content = stack;
        }
        else if ((key.Action is KeyboardKeyAction.Backspace or KeyboardKeyAction.Enter) && !key.ShowLabelText)
        {
            // 退格 / 回车用线框图标，图标颜色跟随键帽前景色；「组词」等 Enter 显示文字。
            button.Content = CreateKeyIcon(key.Action, spec.IconSize);
        }
        else if (key.Action is KeyboardKeyAction.PagePrevious or KeyboardKeyAction.PageNext)
        {
            // 符号滚动用开源箭头图标，比 ◀ ▶ 字符在不同字体下的大小和基线更稳定。
            button.Content = CreateKeyIcon(key.Action, spec.IconSize);
        }
        else if (key.Action == KeyboardKeyAction.Space)
        {
            // 空格键直接显示「空格」文字：原来画成一条短横容易被误认成减号 / 横杠。
            button.Content = new TextBlock
            {
                Text = "空格",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = textFontSize,
            };
        }
        else
        {
            // 显示文本按语义决定：
            //  - 中/英/单词切换键：跟随 ViewModel 三态文案（中文·英 / 英文·中 / 单词模式）；
            //  - 英文态标点键：显示半角 Ascii（, . 等），所见即所得；
            //  - 英文字母键：键帽按「小写/大写」键状态显示（BuildLetters 已生成），不再强制大写；
            //  - 拼音态字母键：保持键帽印大写的惯例（实际输入仍按拼音编码，与显示无关）。
            var isEnglish = context.IsEnglish;
            var displayLabel = key.Action switch
            {
                KeyboardKeyAction.SwitchLanguage => context.LanguageToggleLabel ?? key.Label,
                KeyboardKeyAction.Text when isEnglish && key.Ascii is not null => key.Ascii,
                KeyboardKeyAction.Letter when isEnglish => key.Label,
                KeyboardKeyAction.Letter => key.Label.ToUpperInvariant(),
                _ => key.Label,
            };
            var label = new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = textFontSize,
            };
            if (isSymbolKey)
            {
                label.FontFamily = ContainsEmoji(displayLabel) ? EmojiKeyFontFamily : SymbolKeyFontFamily;
            }
            // 中文·英 的间隔号在字体里是小号字形，直接跟汉字同号渲染会显得
            // 「高度不一致 / 大小不一致」；单独放大间隔号并居中基线。
            if (displayLabel.Contains('·'))
            {
                var parts = displayLabel.Split('·');
                for (var i = 0; i < parts.Length; i++)
                {
                    if (parts[i].Length > 0)
                    {
                        label.Inlines.Add(new System.Windows.Documents.Run(parts[i]));
                    }
                    if (i < parts.Length - 1)
                    {
                        label.Inlines.Add(new System.Windows.Documents.Run("·")
                        {
                            FontSize = Math.Round(textFontSize * 1.5, 1),
                            BaselineAlignment = System.Windows.BaselineAlignment.Center,
                        });
                    }
                }
            }
            else
            {
                label.Text = displayLabel;
            }
            // 与其它按键统一字体 / 渲染模式，不加粗、不切 Display 点阵字形。
            button.Content = label;
        }

        return button;
    }

    /// <summary>
    /// 一帧键盘的「统一缩放规格」。整块键盘共用同一个键高，字号 / 内边距 / 图标尺寸 /
    /// 按键样式都只依赖键高，每帧在 BuildRows 里算一次、由所有按键共享。
    /// 优化前每颗键（60+）都各自 LabelFontSize / KeyPadding / SecondaryFontSize /
    /// FindResource，重复劳动；优化后这些固定开销从 O(键数) 降到 O(1)。
    /// 样式对象只在构造时查一次；其内部画刷仍是 DynamicResource，换肤照常生效。
    /// </summary>
    private sealed class KeyRenderSpec
    {
        public double LabelFontSize { get; }
        public double SymbolFontSize { get; }
        public double SecondaryFontSize { get; }
        public double Padding { get; }
        public double IconSize { get; }

        public Style KeyStyle { get; }
        public Style ModifierStyle { get; }
        public Style AccentStyle { get; }
        public Style EnterStyle { get; }
        public Style ActiveModifierStyle { get; }

        public KeyRenderSpec(VirtualKeyboard owner, double keyHeight, bool textureSkin)
        {
            LabelFontSize = VirtualKeyboardLayouts.LabelFontSize(keyHeight);
            // 符号键放大一档，上限 30（与原逐键逻辑一致）。
            SymbolFontSize = Math.Min(30, Math.Round(LabelFontSize * 1.5, 1));
            SecondaryFontSize = VirtualKeyboardLayouts.SecondaryFontSize(keyHeight);
            // 贴图皮肤：键帽素材自带边框 / 侧壁，Padding 置 0 让贴图铺满整颗按键，
            // 消除“键帽外面又套一圈底色边框”的两层观感（图片本身不动、不裁剪）。
            // 老皮肤无贴图，沿用原 KeyPadding，外观不变。
            Padding = textureSkin ? 0 : VirtualKeyboardLayouts.KeyPadding(keyHeight);
            IconSize = Math.Round(Math.Min(28, (keyHeight * 0.46) + 4), 1);

            // 五种按键样式每帧只查一次，避免逐键 FindResource 遍历资源字典。
            KeyStyle = (Style)owner.FindResource("KeyButtonStyle");
            ModifierStyle = (Style)owner.FindResource("ModifierKeyStyle");
            AccentStyle = (Style)owner.FindResource("AccentKeyStyle");
            EnterStyle = (Style)owner.FindResource("EnterKeyStyle");
            ActiveModifierStyle = (Style)owner.FindResource("ActiveModifierKeyStyle");
        }
    }

    /// <summary>
    /// 判断键帽文本是否需要走内嵌 Noto Emoji：补充平面 emoji、变体选择符 / 键帽组合符，
    /// 以及表情 / 交通工具分类里那些位于 BMP 的 emoji 字符（其余符号仍用系统符号字体）。
    /// </summary>
    private static bool ContainsEmoji(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var ch in text)
        {
            if (char.IsSurrogate(ch) || ch == '\uFE0F' || ch == '\u20E3')
            {
                return true;
            }

            if (EmojiBmpChars.IndexOf(ch) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private const string EmojiBmpChars = "⌚⌨☀☕☹⛄⛵✈✌✍✏✨❄❣❤⭐⚓⛽";

    /// <summary>
    /// 按可用宽度估算文字能放下的最大字号：中文按 1 个字宽、拉丁 / 数字按 0.56 个字宽；
    /// 放不下就缩字号（不小于 8），保证任何面板宽度下都不裁字。
    /// </summary>
    private static double FitFontSize(string text, double fontSize, double availableWidth, double maxHeight)
    {
        if (string.IsNullOrEmpty(text) || availableWidth <= 0)
        {
            return fontSize;
        }

        var em = 0d;
        foreach (var ch in text)
        {
            em += ch > 0x2E80 ? 1.0 : 0.56;
        }

        if (em <= 0)
        {
            return fontSize;
        }

        var fitted = Math.Min(fontSize, availableWidth / em);
        fitted = Math.Min(fitted, maxHeight);
        return Math.Max(8, Math.Round(fitted, 1));
    }

    /// <summary>退格 / 回车 / 翻页的 Lucide 开源线框图标（描边颜色跟随键帽前景）。
    /// iconSize 由每帧的 KeyRenderSpec 按统一键高算好后传入，不再逐键重复算。</summary>
    private System.Windows.Shapes.Path CreateKeyIcon(KeyboardKeyAction action, double iconSize)
    {
        var icon = new System.Windows.Shapes.Path
        {
            Data = action switch
            {
                KeyboardKeyAction.Backspace => AppIcons.Backspace,
                KeyboardKeyAction.PagePrevious => AppIcons.ChevronLeft,
                KeyboardKeyAction.PageNext => AppIcons.ChevronRight,
                _ => AppIcons.Enter,
            },
            StrokeThickness = 1.7,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = iconSize,
            Height = iconSize,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        icon.SetBinding(
            System.Windows.Shapes.Shape.StrokeProperty,
            new Binding(nameof(Control.Foreground))
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ButtonBase), 1),
            });

        return icon;
    }

    private void OnKeyButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.Tag is not VirtualKeyboardKey key)
        {
            return;
        }

        switch (key.Action)
        {
            case KeyboardKeyAction.Shift:
                _shift = !_shift;
                Rebuild();
                return;

            case KeyboardKeyAction.Segment:
                // 「分词」键：拼音模式且有未上屏编码时插入音节分隔符（xi + 分词 + an → xi'an）；
                // 无编码 / 英文模式时回退为 Shift，保留 26 键的大小写切换能力。
                if (_viewModel is not null && _viewModel.InsertSegmentSeparator())
                {
                    return;
                }

                _shift = !_shift;
                Rebuild();
                return;

            case KeyboardKeyAction.WordModeToggle:
                // 英文直上屏面的「小写 / 大写」开关（单词面则显示「单词」，仍走单词模式切换）。
                // 属性变更会触发键盘重建（键帽文案 + 高亮），这里不再重复 Rebuild。
                if (_viewModel?.IsEnglishWordMode == true)
                {
                    _viewModel.ToggleEnglishWordMode();
                }
                else
                {
                    _viewModel?.ToggleEnglishLetterCase();
                }
                return;

            case KeyboardKeyAction.SwitchLanguage:
                // 三态循环：中文·英（单击进英文）/ 英文·中（单击回中文、双击进单词）/ 单词模式（单击回英文）。
                HandleLanguageToggleClick();
                return;

            case KeyboardKeyAction.PagePrevious:
                _viewModel?.StepSymbolPageCommand.Execute(-1);
                return;

            case KeyboardKeyAction.PageNext:
                _viewModel?.StepSymbolPageCommand.Execute(1);
                return;

            case KeyboardKeyAction.SwitchLayout:
                ApplyLayoutSwitch(key.Text);
                return;
        }

        _viewModel?.HandleKeyboardKey(key, _shift);

        if (_shift && key.Action == KeyboardKeyAction.Letter)
        {
            _shift = false;
            Rebuild();
        }
    }

    /// <summary>
    /// 「英文·中」键的三态循环点击处理。
    /// 中文态 / 单词态直接切换；英文态需要区分单击（回中文）与双击（进单词模式），
    /// 故单击延迟 DoubleClickMs 执行，期间再次点击判定为双击。
    /// </summary>
    private void HandleLanguageToggleClick()
    {
        if (_viewModel is null)
        {
            return;
        }

        var action = InputModeTransitionPolicy.DecideLanguageToggleClick(
            _viewModel.InputMode, _viewModel.IsEnglishWordMode, _languageClickPending);

        // 刚切入英文态时紧随其后的重复点击视为连点抖动，忽略而不是启动
        // 「250ms 后自动回中文」的单击判定（双击进单词模式不受影响）。
        if (action == InputModeTransitionPolicy.LanguageToggleAction.DoubleClickPending
            && _viewModel.ShouldIgnoreRapidLanguageToggle())
        {
            CancelLanguageClickPending();
            return;
        }

        if (action == InputModeTransitionPolicy.LanguageToggleAction.ToggleLanguage)
        {
            CancelLanguageClickPending();
            _viewModel.ToggleKeyboardLanguage();
            return;
        }

        if (action == InputModeTransitionPolicy.LanguageToggleAction.ToggleWordMode)
        {
            CancelLanguageClickPending();
            _viewModel.ToggleEnglishWordMode();
            return;
        }

        // 英文态首次单击：延迟 DoubleClickMs 判定单击回中文 / 双击进单词。
        _languageClickPending = true;
        if (!_languageDoubleClickTimer.IsEnabled)
        {
            _languageDoubleClickTimer.Start();
        }
    }

    /// <summary>计时器到期：未在窗口期内收到第二次点击才执行单击回中文，模式已变化则不作幽灵切换。</summary>
    private void OnLanguageDoubleClickTick(object? sender, EventArgs e)
    {
        _languageDoubleClickTimer.Stop();
        if (!_languageClickPending)
        {
            return;
        }

        _languageClickPending = false;
        if (_viewModel is not null
            && InputModeTransitionPolicy.ShouldApplyPendingLanguageToggle(_viewModel.InputMode))
        {
            _viewModel.ToggleKeyboardLanguage();
        }
    }

    private void CancelLanguageClickPending()
    {
        _languageClickPending = false;
        _languageDoubleClickTimer.Stop();
    }

    private const int DoubleClickMs = 250;

    /// <summary>符号面板滚轮：一格翻一页，不切分类、不影响其它面板。</summary>
    private void OnKeyboardMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (_viewModel is null || _viewModel.KeyboardFace != PadKeyboardFace.Symbols)
        {
            return;
        }

        _viewModel.StepSymbolPageCommand.Execute(e.Delta > 0 ? -1 : 1);
        e.Handled = true;
    }

    private void ApplyLayoutSwitch(string? target)
    {
        switch (target)
        {
            case "Numbers":
                _viewModel?.SetKeyboardFace(PadKeyboardFace.Numbers);
                break;

            case "Symbols":
                _viewModel?.SetKeyboardFace(PadKeyboardFace.Symbols);
                _symbolCategory = 0;
                _symbolSubPage = 0;
                break;

            // 数字面底行「^_^」：直接打开符号面板的表情符号分类。
            case "Emoji":
                _viewModel?.SetKeyboardFace(PadKeyboardFace.Symbols);
                _symbolCategory = 0;
                _symbolSubPage = 0;
                var emojiIndex = -1;
                for (var i = 0; i < VirtualKeyboardLayouts.SymbolCategoryTitles.Count; i++)
                {
                    if (VirtualKeyboardLayouts.SymbolCategoryTitles[i] == "表情符号")
                    {
                        emojiIndex = i;
                        break;
                    }
                }

                if (emojiIndex >= 0)
                {
                    _viewModel?.SelectSymbolCategoryCommand.Execute(emojiIndex);
                }
                break;

            // 「返回」：二级面板还原进入前的键盘面，主键盘回到手写面板。
            case "Return":
                _viewModel?.ReturnFromKeyboard();
                break;

            case "T9":
                _viewModel?.SetPinyinKeyboardLayout(PinyinKeyboardLayoutMode.T9Nine);
                break;

            case "Qwerty":
                _viewModel?.SetPinyinKeyboardLayout(PinyinKeyboardLayoutMode.Qwerty26);
                break;

            case "Strokes":
                _viewModel?.SetKeyboardFace(PadKeyboardFace.Strokes);
                break;

            case "NineKey":
                _viewModel?.SetKeyboardFace(PadKeyboardFace.NineKey);
                break;

            default:
                _viewModel?.SetKeyboardFace(PadKeyboardFace.Letters);
                break;
        }

        Rebuild();
    }
}
