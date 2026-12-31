using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HandwritingIme.App.Services;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Recognizers;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.ViewModels;

/// <summary>
/// 输入板 ViewModel：四种模式（手写 / 拼音 / 笔画 / 英文符号）共用候选条与上屏管线。
/// 拼音与笔画引擎都在 Core 中，这里只负责状态编排与按键分发。
/// </summary>
public partial class PadViewModel : ObservableObject
{
    private const string IdleHint = "用鼠标、触控笔或手指在手写板上书写";
    /// <summary>手写面板候选条很窄（多文参考图布局），空闲提示必须短。</summary>
    private const string HandwritingIdleHint = "书写后自动识别";
    private const string PinyinHint = "直接键入拼音，例如 nihao / nh；空格上屏首选，←/→ 翻页";
    private const string StrokeHint = "键入五笔画：1横 2竖 3撇 4点 5折，* 通配；空格上屏首选";
    private const string NumbersHint = "数字模式：数字直接上屏";
    private const string SymbolsHint = "符号模式：点符号直接上屏";
    /// <summary>英文字母直上屏的提示，与「小写 / 大写」键状态保持一致；单词模式提示不得出现在这里。</summary>
    private string EnglishLetterHint => IsEnglishUpper ? "英文大写：字母直接上屏" : "英文小写：字母直接上屏";

    private readonly Func<AppSettings> _settingsAccessor;
    private readonly TextCommitService _commitService;
    private readonly DispatcherTimer _autoRecognizeTimer;
    private readonly DispatcherTimer _statusResetTimer;
    private readonly RecognitionThrottle _recognitionThrottle = new(RecognitionThrottle.DefaultDebounceMs);

    /// <summary>最近一次成功上屏的时间戳（TickCount64），供 App 在收起判断里做静默期抑制。</summary>
    public long LastCommitTicks { get; private set; }

    private IRecognizer _recognizer;
    private CancellationTokenSource? _recognitionCts;
    private string? _availabilityMessage;
    private SpeechInputController? _speech;

    private PinyinLexicon? _pinyinLexicon;
    private StrokeEngine? _strokeEngine;
    private UserPinyinDictionary? _userDictionary;
    private PinyinEngine? _pinyinEngine;
    private T9PinyinEngine? _t9Engine;
    private EnglishLexicon? _englishLexicon;
    private UserEnglishDictionary? _englishDictionary;
    private EnglishEngine? _englishEngine;
    private EnglishCaseState _englishCase = new();
    /// <summary>英文「单词」模式：false 为默认字母直上屏，true 为候选词模式。</summary>
    private bool _isEnglishWordMode;
    /// <summary>最近一次切入英文态的时刻，用于忽略紧随其后的重复切换点击。</summary>
    private long _englishEnteredTicks;
    /// <summary>英文字母直上屏的大小写：false 小写、true 大写（以键盘「小写/大写」键为准，忽略物理 CapsLock/Shift）。</summary>
    private bool _isEnglishUpper;
    private readonly List<RecognitionCandidate> _candidatePool = new();
    /// <summary>中文联想：当前候选池是联想结果时，记录已上屏的首字（点选时只补后续部分）。</summary>
    private char? _associationChar;

    /// <summary>进入数字 / 符号二级面板前的键盘面，用于「返回」精确还原（26/9 键、笔画不串面）。</summary>
    private PadKeyboardFace _faceBeforeSecondary = PadKeyboardFace.Letters;

    /// <summary>
    /// 从手写面板的 123 / 符号键进入二级键盘时，内部会先切到拼音模式。
    /// 「返回」必须回到手写面板，而不是停留在拼音字母面。
    /// </summary>
    private bool _secondaryFromHandwriting;

    // 用户词库防抖落盘：实测每次上屏全量序列化 + 覆盖写盘需 7~20ms（同步跑在 UI 线程），
    // 是连续打字黏滞感的直接来源。连续上屏只在停手 1.5 秒后写一次，退出 / 收起时强制刷盘。
    private const int DictionarySaveDelayMs = 1500;
    private DispatcherTimer? _dictionarySaveTimer;
    private bool _userDictionaryDirty;
    private bool _englishDictionaryDirty;

    private const int CandidatePanelPageSize = 30;
    private int _candidatePanelPage;
    private int _pageSize = 8;
    private int _englishSuggestionCount = 8;
    private bool _englishCompletionEnabled = true;
    private bool _englishAutoCorrect = true;
    private bool _englishSentenceCapitalization = true;
    private long _lastInputTimestampMs;

    public PadViewModel(
        IRecognizer recognizer,
        Func<AppSettings> settingsAccessor,
        TextCommitService commitService,
        PinyinLexicon? pinyinLexicon = null,
        StrokeEngine? strokeEngine = null,
        UserPinyinDictionary? userDictionary = null,
        EnglishLexicon? englishLexicon = null,
        UserEnglishDictionary? englishDictionary = null,
        SpeechInputController? speech = null)
    {
        _recognizer = recognizer;
        _settingsAccessor = settingsAccessor;
        _commitService = commitService;
        _pinyinLexicon = pinyinLexicon;
        _strokeEngine = strokeEngine;
        _userDictionary = userDictionary;
        _englishLexicon = englishLexicon;
        _englishDictionary = englishDictionary;

        RebuildPinyinEngine();
        RebuildEnglishEngine();
        UpdateSpeech(speech);
        _autoRecognizeTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(settingsAccessor().AutoRecognizeDelayMs),
        };
        _autoRecognizeTimer.Tick += OnAutoRecognizeTick;

        _statusResetTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(3),
        };
        _statusResetTimer.Tick += (_, _) =>
        {
            _statusResetTimer.Stop();
            if (Candidates.Count == 0)
            {
                StatusText = StatusMessageForMode();
            }
        };

        Strokes.CollectionChanged += (_, _) => OnPropertyChanged(nameof(StrokeSummary));
        // 候选数量决定候选条内均匀分列的列数；行高固定不变，只让文字按列宽/行高缩放。
        Candidates.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CandidateColumnCount));
    }

    /// <summary>当前笔迹（与手写板控件共享同一个集合）。</summary>
    public ObservableCollection<InkStroke> Strokes { get; } = new();

    /// <summary>识别候选，已按得分排序。</summary>
    public ObservableCollection<RecognitionCandidate> Candidates { get; } = new();

    /// <summary>是否已激活。未激活时面板显示水印提示，不影响任何输入功能。</summary>
    [ObservableProperty]
    private bool _isActivated;

    [ObservableProperty]
    private string _statusText = IdleHint;

    [ObservableProperty]
    private string _targetHint = "目标：未记录";

    [ObservableProperty]
    private bool _isRecognizing;

    [ObservableProperty]
    private bool _hasCandidates;

    [ObservableProperty]
    private WritingMode _writingMode = WritingMode.SingleCharacter;

    [ObservableProperty]
    private InputMode _inputMode = InputMode.Handwriting;

    [ObservableProperty]
    private string _inputCode = string.Empty;

    [ObservableProperty]
    private string _codeDisplay = string.Empty;

    [ObservableProperty]
    private int _pageIndex;

    [ObservableProperty]
    private int _pageCount;

    [ObservableProperty]
    private bool _autoRecognize = true;

    [ObservableProperty]
    private double _padWidth = 560;

    [ObservableProperty]
    private double _padHeight = 300;

    [ObservableProperty]
    private bool _isSpeechRecording;

    [ObservableProperty]
    private bool _isSpeechFinalizing;

    [ObservableProperty]
    private bool _isSpeechAvailable = true;

    /// <summary>当前模式下虚拟键盘是否展开（手写模式恒为 false，键盘只属于编码类模式）。</summary>
    [ObservableProperty]
    private bool _isKeyboardVisible;

    /// <summary>键盘当前呈现的面：26 键 / 9 键 / 数字 / 符号 / 五笔画。</summary>
    [ObservableProperty]
    private PadKeyboardFace _keyboardFace = PadKeyboardFace.Letters;

    /// <summary>
    /// 符号面板当前分类索引（历史名称 SymbolPageIndex，对应顶部分类导航）。
    /// ◀▶ 不再改这个值，只改 <see cref="SymbolSubPageIndex"/>。
    /// </summary>
    [ObservableProperty]
    private int _symbolPageIndex;

    /// <summary>当前分类内的页码（上限随分类容量变化，见 <see cref="VirtualKeyboardLayouts.SymbolPageCountOf"/>）。</summary>
    [ObservableProperty]
    private int _symbolSubPageIndex;

    /// <summary>符号面板顶部分类导航条的分类项（文本 + 索引）。</summary>
    public IReadOnlyList<SymbolCategoryItem> SymbolCategories { get; } =
        VirtualKeyboardLayouts.SymbolCategoryTitles
            .Select((title, index) => new SymbolCategoryItem(title, index) { IsSelected = index == 0 })
            .ToArray();

    /// <summary>当前是否处于符号面板（顶部分类导航只在此面显示）。</summary>
    public bool IsSymbolsFace => KeyboardFace == PadKeyboardFace.Symbols;

    /// <summary>拼音键盘布局：26 键 / 9 键（T9）。</summary>
    [ObservableProperty]
    private PinyinKeyboardLayoutMode _pinyinKeyboardLayout = PinyinKeyboardLayoutMode.Qwerty26;

    /// <summary>虚拟键盘按键档位。</summary>
    [ObservableProperty]
    private KeyboardKeySize _keyboardKeySize = KeyboardKeySize.Medium;

    /// <summary>实时识别文字（部分结果）。</summary>
    [ObservableProperty]
    private string _speechPreviewText = string.Empty;

    [ObservableProperty]
    private string _speechStatusText = string.Empty;

    /// <summary>候选模式下可编辑的语音结果。</summary>
    [ObservableProperty]
    private string _speechReviewText = string.Empty;

    [ObservableProperty]
    private bool _hasSpeechReview;

    /// <summary>最近若干帧音量（像素高度），用于录音时的波形条。</summary>
    public ObservableCollection<double> SpeechLevels { get; } = new();

    /// <summary>请求把设置写回磁盘（键盘布局 / 展开状态等即时偏好）。</summary>
    public event EventHandler? SettingsPersistRequested;

    /// <summary>诊断日志输出（App 注入，写入 error.log）。</summary>
    public Action<string>? DiagnosticLog { get; set; }

    /// <summary>
    /// 当前布局规划结果：可见区域集合 + 各行高度。
    /// 内容区（画布 / 虚拟键盘）高度由全局面板高度 <see cref="PadHeight"/> 扣除固定行得出，
    /// 因此所有输入模式共用同一套尺寸，切换模式不再跳变、都随右下角拉伸。
    /// </summary>
    public PadLayout Layout => PadLayoutPlanner.Plan(
        InputMode,
        KeyboardFace,
        IsKeyboardVisible,
        KeyboardKeySize,
        // 语音录音 / 结果评审都挂在画布区，非手写模式也要临时借出这块高度。
        IsSpeechActive || HasSpeechReview,
        ContentAreaHeight,
        // 键盘几何按面板宽度自适应（窗口拉宽 → 键宽变大）。
        PanelWidth,
        // 键盘纵向也贴合面板：用同一块内容区高度反推键高，实现“按键自动匹配面板”。
        ContentAreaHeight);

    /// <summary>
    /// 键盘可用宽度 = 窗口宽度扣掉外框（1px 边框 ×2 + 10 DIP 内边距 ×2）。
    /// 视图里 VirtualKeyboard 的实际宽度就是它，布局规划用同一个值，窗口高度才能和渲染严格对齐。
    /// </summary>
    public double PanelWidth => Math.Max(
        320,
        NmCompat.Clamp(PadWidth, 480, 980) - PadLayoutPlanner.ChromeHeight);

    /// <summary>
    /// 窄面板模式：宽度不足以容纳模式栏全部标签时，缩小间距/边距/字号，
    /// 避免右侧「计算器」等被关闭按钮遮挡。
    /// </summary>
    public bool IsCompactModeBar => PanelWidth < 540;

    /// <summary>当前自适应键高（DIP），用于状态提示与预览核对。</summary>
    public double AdaptiveKeySize => VirtualKeyboardLayouts.Measure(
        PadLayoutPlanner.KeyboardPage(Layout.Face),
        PanelWidth,
        KeyboardKeySize).KeySize;

    /// <summary>是否显示手写画布（手写模式，或语音面板需要宿主区域时）。</summary>
    public bool ShowsCanvas => Layout.ShowsCanvas;

    /// <summary>是否显示键盘本体（折叠键盘或手写模式时为 false）。</summary>
    public bool ShowsKeyboard => Layout.ShowsKeyboard;

    /// <summary>键盘本体高度（不含抬头行），绑定到 VirtualKeyboard.Height。</summary>
    public double KeyboardPanelHeight => ShowsKeyboard
        ? Math.Max(0, Layout.KeyboardHeight - PadLayoutPlanner.KeyboardHeaderHeight)
        : 0;

    /// <summary>
    /// 面板总高度 = 用户拉伸设定的全局高度 <see cref="PadHeight"/>，窗口 Height 绑定到它。
    /// 所有输入模式共用这一个高度值：切模式不跳变，右下角拉伸对所有模式生效。
    /// 手写画布 / 键盘键高由 <see cref="ContentAreaHeight"/> 反推来填满这块高度。
    /// </summary>
    public double TotalHeight => PadHeight;

    /// <summary>
    /// 内容区高度 = 面板总高 − 外框 − 模式条 − 固定候选条。
    /// 候选条不再随候选有无或编码行显隐改变高度，因此切换候选不会让画布 / 键盘跳动。
    /// 手写模式作为画布高度，键盘模式作为键盘目标高度（按键纵向自适应）。
    /// </summary>
    public double ContentAreaHeight
        => Math.Max(
            VirtualKeyboardLayouts.MinimumTouchTarget,
            PadHeight - PadLayoutPlanner.ChromeHeight - PadLayoutPlanner.ModeBarHeight - PadLayoutPlanner.CandidateBarHeight);

    /// <summary>候选条固定行高（位置稳定，不随内容伸缩）。</summary>
    public double CandidateBarHeight => PadLayoutPlanner.CandidateBarHeight;

    /// <summary>
    /// 候选条内的均匀分列数。候选字按可用宽度平分，每格再用 Viewbox 按宽高缩放文字；
    /// 候选很长（英文单词）时自动缩小，不会溢出格子。
    /// </summary>
    public int CandidateColumnCount => Math.Max(1, Candidates.Count);

    /// <summary>候选词展开面板（点击候选行 ▾ 进入，6×5 网格分页）。</summary>
    public ObservableCollection<RecognitionCandidate> CandidatePanelCandidates { get; } = new();

    private bool _isCandidatePanelOpen;

    public bool IsCandidatePanelOpen
    {
        get => _isCandidatePanelOpen;
        private set
        {
            if (_isCandidatePanelOpen == value)
            {
                return;
            }

            _isCandidatePanelOpen = value;
            OnPropertyChanged();
        }
    }

    private int CandidatePanelPageCount
        => Math.Max(1, (_candidatePool.Count + CandidatePanelPageSize - 1) / CandidatePanelPageSize);


    public bool CanCandidatePanelNext => _candidatePanelPage + 1 < CandidatePanelPageCount;

    public string CandidatePanelPageIndicator => $"{_candidatePanelPage + 1}/{CandidatePanelPageCount}";

    /// <summary>
    /// 手写与键盘模式都保留 52 DIP 的顶部模式页签栏：
    /// 多文手写面板顶部同样有 ⚙ 拼音 手写 笔画 数字 ✕ 这一排按钮。
    /// </summary>
    public GridLength ModeBarRowHeight => new(ShowsModeBar ? Layout.ModeBarHeight : 0);

    public bool ShowsModeBar => Layout.Shows(PadRegion.ModeBar) && _settingsAccessor().ShowModeBar;

    /// <summary>顶栏下方的候选条行高恒定；有无候选只改变显示内容，不改变位置与高度。</summary>
    public GridLength CandidateBarRowHeight => new(PadLayoutPlanner.CandidateBarHeight);

    /// <summary>候选条始终占住固定行，避免候选出现 / 消失时键盘和画布上下跳动。</summary>
    public bool ShowsCandidateBar => true;

    /// <summary>
    /// 是否在候选条里显示输入编码行：拼音 / 笔画（编码类）模式且当前有未上屏编码。
    /// 手写模式只显示识别候选，没有编码行。
    /// </summary>
    public bool ShowsCodeLine => IsCodeMode && HasCode;

    /// <summary>
    /// 候选条编码行文本：拼音显示 “ni'hao”，笔画把数字码显示成笔画字符（一丨丿丶フ），英文显示原文。
    /// </summary>
    public string CodeLineText
    {
        get
        {
            var code = CodeDisplay.Length > 0 ? CodeDisplay : InputCode;
            return IsStrokeMode ? ToStrokeGlyphs(code) : code;
        }
    }

    /// <summary>1横 2竖 3撇 4点 5折 → 一丨丿丶フ；通配 * → ＊。字形与笔画键盘键帽严格一致。</summary>
    private static string ToStrokeGlyphs(string code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return code;
        }

        var chars = new char[code.Length];
        for (var i = 0; i < code.Length; i++)
        {
            chars[i] = code[i] switch
            {
                '1' => '一',
                '2' => '丨',
                '3' => '丿',
                '4' => '丶',
                // 键盘第 5 键的字形是「フ」，候选行必须同步，避免"对不上"。
                '5' => 'フ',
                '*' => '＊',
                _ => code[i],
            };
        }

        return new string(chars);
    }

    public GridLength CodeRowRowHeight => new(Layout.CodeRowHeight);

    public GridLength CanvasRowRowHeight => new(Layout.CanvasHeight);

    /// <summary>手写模式按多文参考图去掉底部状态栏；入口移到右键菜单。</summary>
    public GridLength ToolbarRowHeight => new(Layout.ToolbarHeight);

    public bool ShowsToolbar => Layout.Shows(PadRegion.Toolbar);

    public GridLength KeyboardRowRowHeight => new(Layout.KeyboardHeight);

    /// <summary>
    /// 键盘面自身的目标高度：由面板内容区高度驱动，让键盘按键纵向自适应铺满面板。
    /// 键盘规划器据此反推键高，视图渲染也用同一个值，二者严格一致。
    /// </summary>
    public double KeyboardTargetHeight => ShowsKeyboard ? ContentAreaHeight : 0;

    public bool UsesT9Layout => PinyinKeyboardLayout == PinyinKeyboardLayoutMode.T9Nine;

    public string KeyboardButtonLabel => ShowsKeyboard ? "收起键盘" : "键盘";


    /// <summary>手写模式没有键盘，工具栏里的键盘开关一并隐藏。</summary>

    public bool IsSpeechActive => IsSpeechRecording || IsSpeechFinalizing;

    public string SpeechButtonLabel => IsSpeechRecording
        ? "停止"
        : IsSpeechFinalizing
            ? "识别中"
            : "语音";

    /// <summary>请求隐藏面板（Esc / 上屏后 / 托盘切换）。</summary>
    public event EventHandler? HideRequested;

    /// <summary>请求打开设置窗口（参考图工具栏左端的齿轮）。</summary>
    public event EventHandler? SettingsRequested;

    /// <summary>用户正在输入（书写 / 按键）：用于闲置自动隐藏悬浮球的计时复位。</summary>
    public event EventHandler? UserActivityRequested;

    /// <summary>右键菜单「自动弹出」：点击文本框弹出手写板。</summary>
    public bool AutoPopupOnEditText
    {
        get => _settingsAccessor().AutoPopupOnEditText;
        set
        {
            var settings = _settingsAccessor();
            if (settings.AutoPopupOnEditText == value)
            {
                return;
            }

            settings.AutoPopupOnEditText = value;
            SettingsPersistRequested?.Invoke(this, EventArgs.Empty);
            OnPropertyChanged(nameof(AutoPopupOnEditText));
        }
    }

    /// <summary>右键菜单「自动弹出」：点击文本框外关闭手写板。</summary>
    public bool HideOnFocusLeave
    {
        get => _settingsAccessor().HideOnFocusLeave;
        set
        {
            var settings = _settingsAccessor();
            if (settings.HideOnFocusLeave == value)
            {
                return;
            }

            settings.HideOnFocusLeave = value;
            SettingsPersistRequested?.Invoke(this, EventArgs.Empty);
            OnPropertyChanged(nameof(HideOnFocusLeave));
        }
    }

    public IReadOnlyList<string> ChineseSymbols => PunctuationService.ChineseSymbols;

    public IReadOnlyList<string> AsciiSymbols => PunctuationService.AsciiSymbols;

    public string ModeLabel => WritingMode == WritingMode.SingleCharacter ? "单字模式" : "连续模式";

    /// <summary>手写板左下角的小标签（参考图的「单字」chip），点击切换单字 / 连写。</summary>
    public string WritingModeChipLabel => WritingMode == WritingMode.SingleCharacter ? "单字" : "连写";

    public bool IsSingleCharacterMode => WritingMode == WritingMode.SingleCharacter;

    /// <summary>手写板右侧功能栏宽度（与 PadLayoutPlanner 的常量同源）。</summary>
    public double CanvasSidePadWidth => PadLayoutPlanner.CanvasSidePadWidth;

    /// <summary>键盘抬头行的 26 键 / 9 键切换按钮文字。</summary>
    public string PinyinLayoutSwitchLabel => UsesT9Layout ? "26键" : "9键";

    public bool IsHandwritingMode => InputMode == InputMode.Handwriting;

    public bool IsPinyinMode => InputMode == InputMode.Pinyin;

    public bool IsStrokeMode => InputMode == InputMode.Stroke;

    public bool IsEnglishMode => InputMode == InputMode.EnglishSymbol;

    /// <summary>英文「单词」模式开关：默认字母直上屏；打开后走候选词，点候选再上屏。</summary>
    public bool IsEnglishWordMode
    {
        get => _isEnglishWordMode;
        private set => SetProperty(ref _isEnglishWordMode, value);
    }

    /// <summary>
    /// 英文字母直上屏的大小写：false 小写、true 大写。
    /// 用户要求以键盘「小写 / 大写」键为准，忽略物理 CapsLock / Shift；
    /// 键帽显示与实际上屏都跟随这个状态。
    /// </summary>
    public bool IsEnglishUpper
    {
        get => _isEnglishUpper;
        private set => SetProperty(ref _isEnglishUpper, value);
    }

    /// <summary>键盘上的「小写 / 大写」开关：只切换字母直上屏的大小写，不影响单词模式的候选。</summary>
    public void ToggleEnglishLetterCase()
    {
        if (!IsEnglishMode)
        {
            return;
        }

        IsEnglishUpper = !IsEnglishUpper;
        OnPropertyChanged(nameof(LanguageToggleLabel));
        OnPropertyChanged(nameof(CodePlaceholder));
        StatusText = EnglishLetterHint;
    }

    /// <summary>键盘上的「字母 / 单词」开关：切换时丢弃当前预览缓冲，不影响已上屏内容。</summary>
    public void ToggleEnglishWordMode()
    {
        if (!IsEnglishMode)
        {
            return;
        }

        IsEnglishWordMode = !IsEnglishWordMode;
        ClearCodeInternal();
        OnPropertyChanged(nameof(LanguageToggleLabel));
        OnPropertyChanged(nameof(IsLanguageToggleActive));
        OnPropertyChanged(nameof(CodePlaceholder));
        StatusText = IsEnglishWordMode
            ? "单词模式：输入字母后点候选词上屏"
            : EnglishLetterHint;
    }

    /// <summary>
    /// 顶栏「数字」页签选中态：拼音模式且当前键盘面是数字 / 符号时高亮。
    /// 多文参考图的顶栏有「数字」页签（无「英文」页签），故把数字作为一级页签呈现。
    /// </summary>
    public bool IsNumbersTabActive => !IsHandwritingMode
        && KeyboardFace is PadKeyboardFace.Numbers or PadKeyboardFace.Symbols;

    /// <summary>拼音页签高亮：拼音模式且不在数字 / 符号面（与「数字」页签互斥）。</summary>
    public bool IsPinyinTabActive => IsPinyinMode && !IsNumbersTabActive;

    /// <summary>
    /// 顶栏第一页签的高亮：英文态也复用这个位置，切到英文后它显示为「英文」并亮起，
    /// 点一下回到拼音。参考图顶栏没有独立英文页签，不能凭空多出一个按钮。
    /// </summary>
    public bool IsFirstModeTabActive => IsPinyinTabActive || (IsEnglishMode && !IsNumbersTabActive);

    /// <summary>第一页签文案：英文态显示「英文」，其余显示「拼音」。</summary>
    public string FirstModeTabLabel => IsEnglishMode ? "英文" : "拼音";

    /// <summary>
    /// 键盘底行「中 / 英 / 单词」切换键的显示文案，三态循环：
    /// 中文态「中文·英」（单击进英文）→ 英文态「英文·中」（单击回中文、双击进单词）
    /// → 单词态「单词模式」（单击回英文）。
    /// </summary>
    public string LanguageToggleLabel => IsEnglishMode
        ? (IsEnglishWordMode ? "单词模式" : "英文·中")
        : "中文·英";

    /// <summary>语言切换键是否处于单词模式激活态（决定键帽高亮配色）。</summary>
    public bool IsLanguageToggleActive => IsEnglishMode && IsEnglishWordMode;

    public bool IsCodeMode => IsPinyinMode || IsStrokeMode;

    /// <summary>编码行是否显示：拼音 / 笔画 / 英文的字母键盘下显示；数字 / 符号面板与手写模式隐藏。</summary>
    public bool ShowsCodeInput => Layout.ShowsCodeRow;

    public bool HasCode => InputCode.Length > 0;

    public bool HasPages => PageCount > 1;

    public bool CanPreviousPage => PageIndex > 0;

    public bool CanNextPage => PageIndex + 1 < PageCount;

    public string PageIndicator => PageCount > 1 ? $"{PageIndex + 1}/{PageCount}" : string.Empty;

    public string InputModeLabel => InputMode switch
    {
        InputMode.Pinyin => "拼音",
        InputMode.Stroke => "笔画",
        InputMode.EnglishSymbol => "英文",
        _ => "手写",
    };

    public string CodePlaceholder => KeyboardFace switch
    {
        PadKeyboardFace.Numbers => "数字键盘：点数字直接上屏，下排为常用标点",
        PadKeyboardFace.Symbols => "标点面板：点符号直接上屏（中文全角 / 英文半角）",
        _ => InputMode switch
        {
            InputMode.Pinyin => UsesT9Layout
                ? "九键拼音：2=abc 3=def … 9=wxyz，0 为空格"
                : "输入拼音：nihao / nh / nih",
            InputMode.EnglishSymbol => IsEnglishWordMode
                ? "单词模式：hel → hello；点候选上屏"
                : (IsEnglishUpper ? "英文大写：字母直接上屏，点「英文·中」双击进单词" : "英文小写：字母直接上屏，点「英文·中」双击进单词"),
            _ => "输入五笔画：1横 2竖 3撇 4点 5折，* 通配",
        },
    };

    public string StrokeSummary => Strokes.Count == 0 ? "无笔迹" : $"{Strokes.Count} 笔";

    public string RecognizerName => _recognizer.Name;

    partial void OnWritingModeChanged(WritingMode value)
    {
        OnPropertyChanged(nameof(ModeLabel));
        OnPropertyChanged(nameof(WritingModeChipLabel));
        OnPropertyChanged(nameof(IsSingleCharacterMode));
        Candidates.Clear();
        HasCandidates = false;
        ScheduleAutoRecognize();
    }

    partial void OnInputModeChanged(InputMode value)
    {
        // 离开英文模式时清零「单词」子态：残留的 IsEnglishWordMode 会让拼音态点
        // 「中文·英」先走 ToggleEnglishWordMode（被 !IsEnglishMode 拦下）而毫无反应。
        if (InputModeTransitionPolicy.ShouldClearEnglishWordMode(value) && IsEnglishWordMode)
        {
            IsEnglishWordMode = false;
            OnPropertyChanged(nameof(LanguageToggleLabel));
            OnPropertyChanged(nameof(IsLanguageToggleActive));
            OnPropertyChanged(nameof(CodePlaceholder));
        }

        // 所有模式相关的派生属性统一并入 NotifyLayoutBindings，在同一 UI 帧去重通知，
        // 避免逐个通知引发多次键盘排版（实测一次逐条通知约 35ms，合并后只刷新一次）。
        // 每个模式有各自的键盘面与展开状态，切换时恢复（不再“一种布局打天下”）。
        KeyboardFace = FaceForMode(value);
        IsKeyboardVisible = ExpandedForMode(value, _settingsAccessor());
        OnLayoutChanged();
    }

    partial void OnKeyboardFaceChanged(PadKeyboardFace value)
    {
        // 每次进入符号面板都从「常规标点」开始，分类导航与键盘页保持一致。
        if (value == PadKeyboardFace.Symbols)
        {
            SymbolPageIndex = 0;
            SymbolSubPageIndex = 0;
        }
        // 键盘面变化时同步提示文案（数字 / 符号是直接上屏面板，提示与模式页不同）。
        StatusText = StatusMessageForMode();
        OnLayoutChanged();
    }

    partial void OnKeyboardKeySizeChanged(KeyboardKeySize value)
    {
        OnLayoutChanged();
    }

    partial void OnInputCodeChanged(string value)
    {
        OnPropertyChanged(nameof(HasCode));
        OnPropertyChanged(nameof(CodePlaceholder));
        OnPropertyChanged(nameof(ShowsCodeLine));
        OnPropertyChanged(nameof(CodeLineText));
        OnPropertyChanged(nameof(CandidateBarRowHeight));
        OnPropertyChanged(nameof(ContentAreaHeight));
        OnPropertyChanged(nameof(CanvasRowRowHeight));
        OnPropertyChanged(nameof(KeyboardPanelHeight));
    }

    /// <summary>
    /// 编码显示串变化时同步刷新候选条：CodeDisplay 由引擎查询填充 / 清空，
    /// 若不转发属性变更，清空后旧编码会残留在候选条上（"已输入的依然显示"）。
    /// </summary>
    partial void OnCodeDisplayChanged(string value)
    {
        OnPropertyChanged(nameof(CodeLineText));
    }

    partial void OnPageIndexChanged(int value)
    {
        OnPropertyChanged(nameof(CanPreviousPage));
        OnPropertyChanged(nameof(CanNextPage));
        OnPropertyChanged(nameof(PageIndicator));
    }

    partial void OnPageCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasPages));
        OnPropertyChanged(nameof(CanPreviousPage));
        OnPropertyChanged(nameof(CanNextPage));
        OnPropertyChanged(nameof(PageIndicator));
    }

    partial void OnIsSpeechRecordingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsSpeechActive));
        OnPropertyChanged(nameof(SpeechButtonLabel));
        OnLayoutChanged();
    }

    partial void OnIsSpeechFinalizingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsSpeechActive));
        OnPropertyChanged(nameof(SpeechButtonLabel));
        OnLayoutChanged();
    }

    partial void OnIsKeyboardVisibleChanged(bool value) => OnLayoutChanged();

    partial void OnHasSpeechReviewChanged(bool value) => OnLayoutChanged();

    partial void OnPadHeightChanged(double value) => OnLayoutChanged();

    partial void OnPadWidthChanged(double value) => OnLayoutChanged();

    /// <summary>窗口高度变化通知（WPF 无边框窗 Height 绑定偶发不刷新，窗口直接订阅此事件同步高度）。</summary>
    private Action<double>? _heightChanged;

    public event Action<double>? HeightChanged
    {
        add
        {
            // 启动时 ApplySettings 会在窗口创建之前触发一次 OnLayoutChanged，
            // 去重缓存已记下当前高度；窗口随后订阅时必须重置缓存，否则同一高度的
            // 后续布局变化都被吞掉，窗口绑定失效时再也不会收到纠正（面板被拉长）。
            if (_heightChanged is null)
            {
                _lastNotifiedWindowHeight = -1;
                _lastNotifiedWindowWidth = -1;
            }
            _heightChanged += value;
        }
        remove => _heightChanged -= value;
    }

    private bool _layoutNotificationsPending;
    private double _lastNotifiedWindowHeight = -1;
    private double _lastNotifiedWindowWidth = -1;

    /// <summary>布局变化后统一刷新所有与区域 / 高度相关的绑定。</summary>
    private void OnLayoutChanged()
    {
        // 窗口高度同步给窗口本身（保证弹板第一帧不跳动）；
        // 一次模式切换会连续改动 InputMode / KeyboardFace / IsKeyboardVisible，
        // 这里按值去重，避免同一高度触发多次 SetWindowPos 拖慢切换。
        var height = TotalHeight;
        var width = PadWidth;
        if (Math.Abs(height - _lastNotifiedWindowHeight) > 0.01
            || Math.Abs(width - _lastNotifiedWindowWidth) > 0.01)
        {
            _lastNotifiedWindowHeight = height;
            _lastNotifiedWindowWidth = width;
            _heightChanged?.Invoke(height);
        }
        if (_layoutNotificationsPending)
        {
            return;
        }

        _layoutNotificationsPending = true;
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() =>
        {
            _layoutNotificationsPending = false;
            NotifyLayoutBindings();
        }), DispatcherPriority.DataBind);
    }

    /// <summary>布局通知去重缓存：值未变化的属性不再发 PropertyChanged，避免键盘整块重复排版。</summary>
    private readonly Dictionary<string, object?> _lastLayoutNotification = new(StringComparer.Ordinal);

    private void NotifyLayoutBindingIfChanged(string name, object? value)
    {
        if (_lastLayoutNotification.TryGetValue(name, out var last) && Equals(last, value))
        {
            return;
        }

        _lastLayoutNotification[name] = value;
        OnPropertyChanged(name);
    }

    private void NotifyLayoutBindings()
    {
        NotifyLayoutBindingIfChanged(nameof(Layout), Layout);
        NotifyLayoutBindingIfChanged(nameof(TotalHeight), TotalHeight);
        NotifyLayoutBindingIfChanged(nameof(ContentAreaHeight), ContentAreaHeight);
        NotifyLayoutBindingIfChanged(nameof(ShowsCanvas), ShowsCanvas);
        NotifyLayoutBindingIfChanged(nameof(ShowsCodeInput), ShowsCodeInput);
        NotifyLayoutBindingIfChanged(nameof(ShowsKeyboard), ShowsKeyboard);
        NotifyLayoutBindingIfChanged(nameof(KeyboardPanelHeight), KeyboardPanelHeight);
        NotifyLayoutBindingIfChanged(nameof(KeyboardButtonLabel), KeyboardButtonLabel);
        NotifyLayoutBindingIfChanged(nameof(CodePlaceholder), CodePlaceholder);
        NotifyLayoutBindingIfChanged(nameof(ModeBarRowHeight), ModeBarRowHeight);
        NotifyLayoutBindingIfChanged(nameof(ShowsModeBar), ShowsModeBar);
        NotifyLayoutBindingIfChanged(nameof(CodeRowRowHeight), CodeRowRowHeight);
        NotifyLayoutBindingIfChanged(nameof(CanvasRowRowHeight), CanvasRowRowHeight);
        NotifyLayoutBindingIfChanged(nameof(ToolbarRowHeight), ToolbarRowHeight);
        NotifyLayoutBindingIfChanged(nameof(ShowsToolbar), ShowsToolbar);
        NotifyLayoutBindingIfChanged(nameof(KeyboardRowRowHeight), KeyboardRowRowHeight);
        NotifyLayoutBindingIfChanged(nameof(KeyboardTargetHeight), KeyboardTargetHeight);
        NotifyLayoutBindingIfChanged(nameof(PanelWidth), PanelWidth);
        NotifyLayoutBindingIfChanged(nameof(IsCompactModeBar), IsCompactModeBar);
        NotifyLayoutBindingIfChanged(nameof(AdaptiveKeySize), AdaptiveKeySize);
        NotifyLayoutBindingIfChanged(nameof(CandidateBarRowHeight), CandidateBarRowHeight);
        NotifyLayoutBindingIfChanged(nameof(ShowsCandidateBar), ShowsCandidateBar);
        NotifyLayoutBindingIfChanged(nameof(ShowsCodeLine), ShowsCodeLine);
        OnPropertyChanged(nameof(CodeLineText));
        // 模式页签与键盘面派生属性：原在 OnInputModeChanged / OnKeyboardFaceChanged 逐条通知，
        // 现在与布局属性一并去重刷新，一次模式切换只产生一轮绑定更新。
        NotifyLayoutBindingIfChanged(nameof(IsHandwritingMode), IsHandwritingMode);
        NotifyLayoutBindingIfChanged(nameof(IsPinyinMode), IsPinyinMode);
        NotifyLayoutBindingIfChanged(nameof(IsStrokeMode), IsStrokeMode);
        NotifyLayoutBindingIfChanged(nameof(IsEnglishMode), IsEnglishMode);
        NotifyLayoutBindingIfChanged(nameof(IsCodeMode), IsCodeMode);
        NotifyLayoutBindingIfChanged(nameof(InputModeLabel), InputModeLabel);
        NotifyLayoutBindingIfChanged(nameof(IsNumbersTabActive), IsNumbersTabActive);
        NotifyLayoutBindingIfChanged(nameof(IsPinyinTabActive), IsPinyinTabActive);
        NotifyLayoutBindingIfChanged(nameof(IsFirstModeTabActive), IsFirstModeTabActive);
        NotifyLayoutBindingIfChanged(nameof(FirstModeTabLabel), FirstModeTabLabel);
        NotifyLayoutBindingIfChanged(nameof(LanguageToggleLabel), LanguageToggleLabel);
        NotifyLayoutBindingIfChanged(nameof(IsLanguageToggleActive), IsLanguageToggleActive);
        NotifyLayoutBindingIfChanged(nameof(IsSymbolsFace), IsSymbolsFace);
    }

    /// <summary>候选内容变化只刷新文字与状态；候选条行高固定，不再触发高度跳变。</summary>
    partial void OnHasCandidatesChanged(bool value)
    {
        OnPropertyChanged(nameof(CandidateBarRowHeight));
        OnPropertyChanged(nameof(ShowsCandidateBar));
        OnPropertyChanged(nameof(ContentAreaHeight));
        OnPropertyChanged(nameof(CanvasRowRowHeight));
        OnPropertyChanged(nameof(KeyboardPanelHeight));
        OnPropertyChanged(nameof(TotalHeight));
        _heightChanged?.Invoke(TotalHeight);
    }

    /// <summary>模式对应的键盘面。</summary>
    public static PadKeyboardFace FaceForMode(InputMode mode, PinyinKeyboardLayoutMode pinyinLayout)
        => mode switch
        {
            InputMode.Handwriting => PadKeyboardFace.None,
            InputMode.Stroke => PadKeyboardFace.Strokes,
            InputMode.EnglishSymbol => PadKeyboardFace.Letters,
            _ => pinyinLayout == PinyinKeyboardLayoutMode.T9Nine
                ? PadKeyboardFace.NineKey
                : PadKeyboardFace.Letters,
        };

    private PadKeyboardFace FaceForMode(InputMode mode) => FaceForMode(mode, PinyinKeyboardLayout);

    /// <summary>该模式下键盘是否展开（手写模式永远不展开）。</summary>
    public static bool ExpandedForMode(InputMode mode, AppSettings settings)
    {
        NmCompat.ThrowIfNull(settings);

        return mode switch
        {
            InputMode.Pinyin => settings.KeyboardExpandedInPinyin,
            InputMode.Stroke => settings.KeyboardExpandedInStroke,
            InputMode.EnglishSymbol => settings.KeyboardExpandedInEnglish,
            _ => false,
        };
    }

    /// <summary>切换键盘的二级面板（数字 / 符号 / 26 键 / 9 键 / 五笔画）。</summary>
    public void SetKeyboardFace(PadKeyboardFace face)
    {
        var normalized = PadLayoutPlanner.NormalizeFace(InputMode, face);

        // 拼音模式下“字母面”由 26 键 / 9 键设置决定，避免从标点页返回时跳回 26 键。
        if (normalized == PadKeyboardFace.Letters && IsPinyinMode && UsesT9Layout)
        {
            normalized = PadKeyboardFace.NineKey;
        }

        if (KeyboardFace == normalized)
        {
            return;
        }

        // 进入数字 / 符号二级面板前记住主面；返回时精确还原，不串到别的输入法。
        if (normalized is PadKeyboardFace.Numbers or PadKeyboardFace.Symbols
            && KeyboardFace is not (PadKeyboardFace.Numbers or PadKeyboardFace.Symbols))
        {
            _faceBeforeSecondary = KeyboardFace;
        }

        KeyboardFace = normalized;

        // 数字 / 符号面板没有编码行，进入时清掉未上屏编码与残留候选，
        // 避免“看不见的编码”被空格上屏，也保证候选行显示当前面板的提示文案。
        if (normalized is PadKeyboardFace.Numbers or PadKeyboardFace.Symbols)
        {
            ClearCodeInternal();
            StatusText = StatusMessageForMode();
        }
    }

    // 键盘风格 / 图标配色预览：临时切到拼音 26 键展示键帽，关闭设置后还原。
    private InputMode? _stylePreviewMode;
    private PinyinKeyboardLayoutMode? _stylePreviewLayout;
    private bool? _stylePreviewVisible;

    /// <summary>选择键盘风格 / 图标配色时调用：临时切到拼音 26 键字母面展示效果。</summary>
    public void EnterKeyboardStylePreview()
    {
        if (_stylePreviewMode is null)
        {
            _stylePreviewMode = InputMode;
            _stylePreviewLayout = PinyinKeyboardLayout;
            _stylePreviewVisible = IsKeyboardVisible;
        }

        // 拼音键盘只是键帽布局，词库未就绪也能即时预览。
        if (InputMode != InputMode.Pinyin)
        {
            SetInputMode(InputMode.Pinyin);
        }

        PinyinKeyboardLayout = PinyinKeyboardLayoutMode.Qwerty26;
        KeyboardFace = PadKeyboardFace.Letters;
        IsKeyboardVisible = true;
    }

    /// <summary>设置窗口关闭时还原预览前的输入状态（只还原模式/布局，风格由正常设置链路决定）。</summary>
    public void ExitKeyboardStylePreview()
    {
        if (_stylePreviewMode is not { } mode)
        {
            return;
        }

        var layout = _stylePreviewLayout;
        var visible = _stylePreviewVisible;
        _stylePreviewMode = null;
        _stylePreviewLayout = null;
        _stylePreviewVisible = null;

        if (layout is { } l)
        {
            PinyinKeyboardLayout = l;
        }
        if (InputMode != mode)
        {
            SetInputMode(mode);
        }
        KeyboardFace = FaceForMode(InputMode);
        if (visible is { } v)
        {
            IsKeyboardVisible = v;
        }
    }

    /// <summary>数字 / 符号面板的「返回」：回到进入前的键盘面（26/9 键、笔画、英文各自还原）。</summary>
    public void ReturnFromSecondaryFace()
    {
        // 手写面板 -> 123 / 符号 -> 二级键盘：返回时回到手写面板，不落到拼音字母面。
        if (_secondaryFromHandwriting)
        {
            _secondaryFromHandwriting = false;
            _faceBeforeSecondary = PadKeyboardFace.None;
            if (InputMode != InputMode.Handwriting)
            {
                SetInputMode(InputMode.Handwriting);
            }
            else
            {
                ClearCodeInternal();
                KeyboardFace = PadKeyboardFace.None;
                IsKeyboardVisible = false;
                StatusText = StatusMessageForMode();
            }

            return;
        }

        var target = _faceBeforeSecondary;
        if (target is PadKeyboardFace.Numbers or PadKeyboardFace.Symbols or PadKeyboardFace.None)
        {
            target = FaceForMode(InputMode);
        }

        _faceBeforeSecondary = FaceForMode(InputMode);
        SetKeyboardFace(target);
    }

    /// <summary>
    /// 键盘底行「返回」键：在数字 / 符号二级面板还原上一层键盘面；
    /// 在主键盘（26 键 / 九键 / 五笔画 / 英文）则回到手写面板。
    /// </summary>
    public void ReturnFromKeyboard()
    {
        if (KeyboardFace is PadKeyboardFace.Numbers or PadKeyboardFace.Symbols)
        {
            ReturnFromSecondaryFace();
            return;
        }

        SetInputMode(InputMode.Handwriting);
    }

    partial void OnPinyinKeyboardLayoutChanged(PinyinKeyboardLayoutMode value)
    {
        OnPropertyChanged(nameof(UsesT9Layout));
        OnPropertyChanged(nameof(PinyinLayoutSwitchLabel));
        OnPropertyChanged(nameof(CodePlaceholder));

        if (IsPinyinMode)
        {
            // 26 键 ⇄ 9 键只影响拼音模式：键盘面与面板高度都要跟着变。
            SetKeyboardFace(value == PinyinKeyboardLayoutMode.T9Nine
                ? PadKeyboardFace.NineKey
                : PadKeyboardFace.Letters);
            RefreshPinyinCandidates();
        }
    }

    /// <summary>
    /// 应用设置。applyDefaultInputMode 仅启动时为 true：运行中保存设置不应把用户当前
    /// 切换的输入模式重置回 DefaultInputMode（默认输入方式只在软件启动时生效）。
    /// </summary>
    public void ApplySettings(AppSettings settings, bool applyDefaultInputMode = true)
    {
        NmCompat.ThrowIfNull(settings);

        WritingMode = settings.WritingMode;
        AutoRecognize = settings.AutoRecognize;
        PadWidth = settings.PadWidth;
        PadHeight = settings.PadHeight;
        KeyboardKeySize = settings.KeyboardKeySize;
        PinyinKeyboardLayout = settings.PinyinKeyboardLayout;
        _pageSize = NmCompat.Clamp(settings.CandidateCount, 1, 20);
        _englishCompletionEnabled = settings.EnglishCompletion;
        _englishSuggestionCount = NmCompat.Clamp(settings.EnglishSuggestionCount, 1, 20);
        _englishAutoCorrect = settings.EnglishAutoCorrect;
        _englishSentenceCapitalization = settings.EnglishSentenceCapitalization;
        _englishCase = new EnglishCaseState(_englishSentenceCapitalization);
        _autoRecognizeTimer.Interval = TimeSpan.FromMilliseconds(settings.AutoRecognizeDelayMs);
        _recognitionThrottle.DebounceMs = settings.AutoRecognizeDelayMs;
        _recognitionThrottle.Reset();
        RebuildPinyinEngine();
        RebuildEnglishEngine();
        // 「默认键盘 = 数字」是启动项：落到拼音模式并展开数字键盘面，
        // 与顶栏「数字」页签的表现一致，但不参与模式循环切换。
        // 词库异步加载不阻塞模式与键盘面：切模式和按键布局随时可用。
        var defaultNumbers = applyDefaultInputMode && settings.DefaultInputMode == InputMode.Numbers;
        if (applyDefaultInputMode)
        {
            SetInputMode(defaultNumbers ? InputMode.Pinyin : settings.DefaultInputMode);
        }

        // 保存设置时不切模式，只按当前模式恢复布局（用户运行中切换的模式保持状态）。
        KeyboardFace = defaultNumbers ? PadKeyboardFace.Numbers : FaceForMode(InputMode);
        _faceBeforeSecondary = FaceForMode(InputMode);
        IsKeyboardVisible = defaultNumbers || ExpandedForMode(InputMode, settings);
        OnLayoutChanged();
    }

    /// <summary>
    /// 设置窗口实时预览专用：只刷新外观相关字段（面板尺寸 / 键帽字号 / 键盘布局 /
    /// 候选数 / 模式条），不重建拼音 / 英文引擎、不切换输入模式、不清空当前编码，
    /// 让用户在写字板保持打开的状态下即时看到改动。
    /// </summary>
    public void ApplyVisualPreview(AppSettings settings)
    {
        NmCompat.ThrowIfNull(settings);

        // 面板尺寸直接 clamp 赋值（不走 ResizePanel，避免预览期间触发落盘）；
        // 这些字段都是 ObservableProperty，赋值即刷新布局。
        PadWidth = NmCompat.Clamp(Math.Round(settings.PadWidth),
            VirtualKeyboardLayouts.MinimumPanelWidth, VirtualKeyboardLayouts.MaximumPanelWidth);
        PadHeight = NmCompat.Clamp(Math.Round(settings.PadHeight),
            VirtualKeyboardLayouts.MinimumPanelHeight, VirtualKeyboardLayouts.MaximumPanelHeight);
        KeyboardKeySize = settings.KeyboardKeySize;
        PinyinKeyboardLayout = settings.PinyinKeyboardLayout;
        _pageSize = NmCompat.Clamp(settings.CandidateCount, 1, 20);

        // 键盘面可能随布局变化，但保持当前输入模式与编码不变。
        KeyboardFace = FaceForMode(InputMode);
        OnPropertyChanged(nameof(ShowsModeBar));
        OnLayoutChanged();
    }

    /// <summary>词库异步加载完成后注入（App 启动时避免阻塞托盘创建）。</summary>
    public void SetInputEngines(PinyinLexicon? pinyinLexicon, StrokeEngine? strokeEngine, EnglishLexicon? englishLexicon = null)
    {
        _pinyinLexicon = pinyinLexicon;
        _strokeEngine = strokeEngine;
        _englishLexicon = englishLexicon;
        RebuildPinyinEngine();
        RebuildEnglishEngine();

        // 词库就绪后只刷新当前模式的候选，不重放/覆盖用户已经选定的模式与键盘面
        // （否则启动时的「数字 / 拼音 / 笔画」默认键盘会在加载完成后被跳回其它面）。
        if (InputMode is InputMode.Pinyin or InputMode.Stroke or InputMode.EnglishSymbol)
        {
            RefreshCodeCandidates();
        }
    }

    public void SetInputMode(InputMode mode)
    {
        if (InputMode == mode)
        {
            return;
        }

        // 拼音 / 数字 / 笔画键盘只是键帽布局，词库或码表加载期间也允许立即切换；
        // 若用户在词库就绪前输入编码，由 RefreshPinyinCandidates / RefreshStrokeCandidates
        // 给出「加载中，请稍等」提示。
        _secondaryFromHandwriting = false;

        ClearCodeInternal();

        if (InputMode == InputMode.Handwriting && mode != InputMode.Handwriting)
        {
            _autoRecognizeTimer.Stop();
            CancelRecognition();
        }

        InputMode = mode;
        _faceBeforeSecondary = FaceForMode(mode);
        if (mode == InputMode.EnglishSymbol)
        {
            _englishCase.ResetSession();
            _englishEnteredTicks = NmCompat.TickCount64;
        }

        StatusText = StatusMessageForMode();
        RefreshCodeCandidates();
    }

    public void CycleInputMode()
    {
        var next = InputMode switch
        {
            InputMode.Handwriting => InputMode.Pinyin,
            InputMode.Pinyin => InputMode.Stroke,
            InputMode.Stroke => InputMode.EnglishSymbol,
            _ => InputMode.Handwriting,
        };

        SetInputMode(next);
    }

    public void UpdateRecognizer(IRecognizer recognizer)
    {
        _recognizer = recognizer ?? throw new ArgumentNullException(nameof(recognizer));
        OnPropertyChanged(nameof(RecognizerName));
    }

    public void SetAvailability(string? message, bool isAvailable)
    {
        _availabilityMessage = message;

        if (!isAvailable)
        {
            StatusText = message ?? "识别组件不可用";
        }
        else if (Candidates.Count == 0)
        {
            StatusText = StatusMessageForMode();
        }
    }

    public void SetStatus(string message)
    {
        StatusText = message;
        _statusResetTimer.Stop();
        _statusResetTimer.Start();
    }

    /// <summary>注入/替换语音编排器（设置里切换后端或模型路径时会重建）。</summary>
    public void UpdateSpeech(SpeechInputController? speech)
    {
        DetachSpeechEvents();
        _speech = speech;

        if (_speech is null)
        {
            IsSpeechAvailable = false;
            SpeechStatusText = "语音输入未初始化";
            return;
        }

        _speech.StateChanged += OnSpeechStateChanged;
        _speech.PartialTextChanged += OnSpeechPartialTextChanged;
        _speech.Completed += OnSpeechCompleted;
        _speech.LevelChanged += OnSpeechLevelChanged;

        IsSpeechAvailable = true;
        SpeechStatusText = _speech.LastError ?? string.Empty;
    }

    public void SetSpeechAvailability(string? message, bool isAvailable)
    {
        IsSpeechAvailable = isAvailable;
        SpeechStatusText = isAvailable ? string.Empty : message ?? "语音输入不可用";
    }

    private void DetachSpeechEvents()
    {
        if (_speech is null)
        {
            return;
        }

        _speech.StateChanged -= OnSpeechStateChanged;
        _speech.PartialTextChanged -= OnSpeechPartialTextChanged;
        _speech.Completed -= OnSpeechCompleted;
        _speech.LevelChanged -= OnSpeechLevelChanged;
    }

    private void OnSpeechStateChanged(object? sender, SpeechSessionState state)
    {
        IsSpeechRecording = state == SpeechSessionState.Recording;
        IsSpeechFinalizing = state == SpeechSessionState.Finalizing;

        switch (state)
        {
            case SpeechSessionState.Recording:
                SpeechPreviewText = string.Empty;
                SpeechReviewText = string.Empty;
                HasSpeechReview = false;
                SpeechLevels.Clear();
                SpeechStatusText = "正在聆听…（Esc 取消）";
                break;

            case SpeechSessionState.Finalizing:
                SpeechStatusText = "正在识别…";
                break;

            case SpeechSessionState.Canceled:
                SpeechPreviewText = string.Empty;
                SpeechLevels.Clear();
                SpeechStatusText = "已取消语音输入";
                StatusText = "已取消语音输入";
                break;

            case SpeechSessionState.Error:
                SpeechPreviewText = string.Empty;
                SpeechLevels.Clear();
                break;

            case SpeechSessionState.Idle:
                SpeechLevels.Clear();
                SpeechStatusText = string.Empty;
                break;
        }
    }

    private void OnSpeechPartialTextChanged(object? sender, string text)
    {
        SpeechPreviewText = text ?? string.Empty;
    }

    private void OnSpeechLevelChanged(object? sender, double rms)
    {
        // RMS 映射为 3~40 像素的柱高；sqrt 让轻声也能看到起伏。
        var height = NmCompat.Clamp(Math.Sqrt(Math.Max(0, rms)) * 60, 3, 40);
        SpeechLevels.Add(height);

        while (SpeechLevels.Count > 48)
        {
            SpeechLevels.RemoveAt(0);
        }
    }

    private void OnSpeechCompleted(object? sender, SpeechCompletedEventArgs args)
    {
        IsSpeechRecording = false;
        IsSpeechFinalizing = false;
        SpeechLevels.Clear();

        if (args.Error is { } error)
        {
            SpeechPreviewText = string.Empty;
            SpeechStatusText = error.Message;
            StatusText = error.Message;
            return;
        }

        if (args.Canceled)
        {
            SpeechPreviewText = string.Empty;
            SpeechStatusText = "已取消语音输入";
            StatusText = "已取消语音输入";
            return;
        }

        var text = args.FinalText;
        if (string.IsNullOrWhiteSpace(text))
        {
            SpeechPreviewText = string.Empty;
            SpeechStatusText = "没有识别到内容";
            StatusText = "没有识别到内容，请靠近麦克风重试";
            return;
        }

        SpeechStatusText = string.Empty;
        SpeechPreviewText = text;

        if (_settingsAccessor().SpeechResultMode == SpeechResultMode.DirectCommit)
        {
            _ = CommitSpeechTextAsync(text);
        }
        else
        {
            ShowSpeechReview(text);
        }
    }

    private async Task CommitSpeechTextAsync(string text)
    {
        if (await CommitTextAsync(text, recordDictionary: false))
        {
            SpeechPreviewText = string.Empty;
            SpeechStatusText = string.Empty;
        }
    }

    /// <summary>候选模式：把整段文本与分句放进候选条，同时给出可编辑的评审框。</summary>
    private void ShowSpeechReview(string text)
    {
        HasSpeechReview = true;
        SpeechReviewText = text;

        ClearCandidatePool();
        var variants = BuildSpeechVariants(text);
        for (var index = 0; index < variants.Count; index++)
        {
            Candidates.Add(new RecognitionCandidate(variants[index], 1d - index * 0.01, "speech")
            {
                Rank = index + 1,
            });
        }

        PageCount = 0;
        PageIndex = 0;
        HasCandidates = Candidates.Count > 0;
        StatusText = "语音结果已就绪：点击候选上屏，或修改评审框后点「上屏」";
    }

    private static IReadOnlyList<string> BuildSpeechVariants(string text)
    {
        var variants = new List<string> { text };

        var withoutTerminal = text.TrimEnd('。', '！', '？', '…', '；', '，');
        if (withoutTerminal.Length > 0 && !string.Equals(withoutTerminal, text, StringComparison.Ordinal))
        {
            variants.Add(withoutTerminal);
        }

        foreach (var clause in text.Split(
                     new[] { '，', '。', '；', '！', '？', ',', '.', ';', '\n' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = clause.Trim();
            if (trimmed.Length > 1 && !variants.Contains(trimmed, StringComparer.Ordinal))
            {
                variants.Add(trimmed);
            }

            if (variants.Count >= 8)
            {
                break;
            }
        }

        return variants;
    }

    private void ClearSpeechReviewState()
    {
        HasSpeechReview = false;
        SpeechReviewText = string.Empty;
        SpeechPreviewText = string.Empty;
    }

    /// <summary>用户在「编辑…」窗口确认后，用修改后的文本替换评审内容。</summary>
    public void ApplyEditedSpeechReview(string text)
    {
        SpeechReviewText = text ?? string.Empty;
        HasSpeechReview = !string.IsNullOrWhiteSpace(SpeechReviewText);
        ClearCandidatePool();

        if (HasSpeechReview)
        {
            StatusText = "语音结果已修改，点「上屏」注入目标窗口";
        }
    }

    private async Task CancelSpeechAsync()
    {
        if (_speech is null)
        {
            return;
        }

        await _speech.CancelAsync();
        SpeechPreviewText = string.Empty;
        SpeechLevels.Clear();
    }

    public void AddStroke(InkStroke stroke)
    {
        UserActivityRequested?.Invoke(this, EventArgs.Empty);
        if (stroke.IsEmpty || InputMode != InputMode.Handwriting)
        {
            return;
        }

        // 新笔画到来：立刻作废仍在跑的识别，只识别最后一段笔迹。
        CancelRecognition();
        ClearCandidatePool();
        Strokes.Add(stroke);
        _lastInputTimestampMs = NmCompat.TickCount64;
        StatusText = AutoRecognize ? "书写完成，正在等待识别…" : "按 Enter 或点“识别”开始识别";
        ScheduleAutoRecognize();
    }

    public void OnPadShown()
    {
        ClearStrokesInternal();
        ClearCodeInternal(clearCandidates: false);
        RefreshTargetHint();

        HasSpeechReview = false;
        SpeechReviewText = string.Empty;
        SpeechPreviewText = string.Empty;
        if (IsSpeechAvailable)
        {
            SpeechStatusText = string.Empty;
        }

        SpeechLevels.Clear();

        // 保留上次使用的输入模式：默认模式只在启动时由 ApplySettings 写入，
        // 呼出面板不再因为词库尚未加载而把拼音 / 笔画强行打回手写。
        if (InputMode == InputMode.EnglishSymbol)
        {
            _englishCase.ResetSession();
        }

        ApplyCurrentModeLayout();

        // 手写面板候选条很窄，不用冗长的引擎就绪信息挤占候选位；
        // 引擎不可用信息在托盘 / RecognizerName 提示里呈现。
        StatusText = StatusMessageForMode();

        if (!AutoRecognize)
        {
            _autoRecognizeTimer.Stop();
        }
    }

    public void OnPadHidden()
    {
        _autoRecognizeTimer.Stop();
        _statusResetTimer.Stop();
        CancelRecognition();

        if (IsSpeechActive)
        {
            _ = CancelSpeechAsync();
        }

        HasSpeechReview = false;
        SpeechReviewText = string.Empty;
        SpeechPreviewText = string.Empty;
        SpeechLevels.Clear();
    }

    /// <summary>
    /// 处理输入板可见时截获的按键（面板是 NOACTIVATE 窗口，键盘事件来自全局低级钩子）。
    /// 返回 true 表示已消费，调用方需要吞掉该按键。
    /// </summary>
    public bool HandleKey(int virtualKey, bool control, bool shift = false, bool capsLock = false)
    {
        if (virtualKey == 0x1B) // Esc：取消语音 / 清空编码（不关闭手写板）。
        {
            if (IsSpeechActive)
            {
                _ = CancelSpeechAsync();
                return true;
            }

            if (HasSpeechReview)
            {
                ClearSpeechReviewState();
                ClearCandidatePool();
                StatusText = "已取消语音结果";
                return true;
            }

            // Esc 不再关闭手写板：用户要求面板只能由热键 / 悬浮球 / 托盘 / 点非输入区收起。
            // 有未完成编码时仍清空编码；无编码时仅吞掉 Esc、面板保持不变。
            if (HasCode)
            {
                ClearCodeInternal();
                StatusText = StatusMessageForMode();
            }

            return true;
        }

        return InputMode switch
        {
            InputMode.Pinyin => HandlePinyinKey(virtualKey, control, shift),
            InputMode.Stroke => HandleStrokeKey(virtualKey, shift),
            InputMode.EnglishSymbol => HandleEnglishKey(virtualKey, control, shift, capsLock),
            _ => HandleHandwritingKey(virtualKey, control),
        };
    }

    /// <summary>
    /// 虚拟键盘按键：只做语义分发，编码与候选复用物理按键那套管线。
    /// </summary>
    public bool HandleKeyboardKey(VirtualKeyboardKey key, bool shift = false)
    {
        UserActivityRequested?.Invoke(this, EventArgs.Empty);
        if (key is null)
        {
            return false;
        }

        switch (key.Action)
        {
            case KeyboardKeyAction.Letter:
                // 英文直上屏模式：大小写以键盘「小写 / 大写」键为准（用户要求忽略物理 CapsLock / Shift）。
                // 仅虚拟键盘这条路径改写 shift；物理键盘（App.OnKeyboardHookKey → HandleKey）不受影响。
                var letterShift = IsEnglishMode && !IsEnglishWordMode ? IsEnglishUpper : shift;
                return HandleKey(key.VirtualKey, control: false, letterShift);

            case KeyboardKeyAction.Digit:
                if (KeyboardFace == PadKeyboardFace.Numbers)
                {
                    // 数字面板用于身份证 / 金额 / 手机号。数字走真实 VK 快通道：
                    // 与物理键盘等价，不写剪贴板、不查 UIA，快速连点也不会冲击 Java AWT（美团收银）。
                    _ = InjectDigitAsync(key.VirtualKey);
                    return true;
                }

                if (IsPinyinMode && KeyboardFace == PadKeyboardFace.NineKey)
                {
                    AppendT9Digit(key.Text ?? key.Label);
                    return true;
                }

                return HandleKey(key.VirtualKey, control: false, shift);

            case KeyboardKeyAction.Wildcard:
                // 五笔画通配：0 在现有笔画编码管线里就是通配符。
                return HandleKey(0x30, control: false, shift);

            case KeyboardKeyAction.GroupWord:
                // 五笔画「组词」：一次性分隔符，不是回车，也不是可反复开关的模式。
                return StartStrokeGroupWord();

            case KeyboardKeyAction.Text:
                // 数字面板的小数点同样走 VK 快通道（VK_OEM_PERIOD），保持金额 / 编号输入跟手。
                if (KeyboardFace == PadKeyboardFace.Numbers && key.VirtualKey != 0)
                {
                    _ = InjectDigitAsync(key.VirtualKey);
                    return true;
                }

                // 标点键：中文模式输出全角（Text），英文模式输出半角（Ascii），都走现有上屏管线。
                _ = CommitPunctuationKey(key);
                return true;

            case KeyboardKeyAction.Space:
                // 数字 / 符号面板是"点什么上屏什么"的直接面板（数字、符号都走 CommitSymbol），
                // 空格也必须直接上屏一个空格，不能复用当前输入模式的候选 / 编码管线：
                // 笔画模式的 HandleStrokeKey(0x20) 在无编码无候选时直接吞掉按键，
                // 于是"从笔画面进入数字键盘再按空格"必现没反应，用户感知为偶尔失效。
                if (KeyboardFace is PadKeyboardFace.Numbers or PadKeyboardFace.Symbols)
                {
                    // 数字面板的空格同样走 VK 快通道；符号面板仍用剪贴板（全角符号无法用 VK 表达）。
                    if (KeyboardFace == PadKeyboardFace.Numbers)
                    {
                        _ = InjectDigitAsync(0x20);
                    }
                    else
                    {
                        // 空格是 ASCII 字符，和数字面板一样走虚拟键快通道，避免连按卡顿。
                        _ = InjectSpaceAsync();
                    }

                    return true;
                }

                return HandleKey(0x20, control: false, shift);

            case KeyboardKeyAction.Enter:
                // 没有候选 / 编码可消费时，回车必须真正发给目标文本框（换行 / 确认）。
                return SendKeyIfUnhandled(0x0D, HandleKey(0x0D, control: false, shift));

            case KeyboardKeyAction.Backspace:
                // 没有笔迹 / 编码可撤销时，退格必须真正删除目标文本框里已有的字符。
                return SendKeyIfUnhandled(0x08, HandleKey(0x08, control: false, shift));

            case KeyboardKeyAction.ClearCode:
                // 参考图笔画面的「清空 / 重输」：清空当前编码，不改变模式。
                ClearCodeCommand.Execute(null);
                return true;

            case KeyboardKeyAction.SwitchLanguage:
                ToggleKeyboardLanguage();
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// 虚拟键盘控制键兜底：面板内部没有可撤销 / 可提交的内容时，把按键注入目标窗口。
    /// </summary>
    private bool SendKeyIfUnhandled(int virtualKey, bool handled)
    {
        if (handled)
        {
            return true;
        }

        _ = InjectVirtualKeyAsync(virtualKey);
        return true;
    }

    private async Task InjectVirtualKeyAsync(int virtualKey)
    {
        try
        {
            var outcome = await _commitService.SendKeyAsync(virtualKey);
            if (!outcome.Success)
            {
                StatusText = $"按键未送达目标窗口：{outcome.Message}";
            }
        }
        catch (Exception ex)
        {
            StatusText = $"按键发送失败：{ex.Message}";
        }
    }

    /// <summary>
    /// 数字面板快通道：数字 / 空格直接发虚拟键，不写剪贴板、不做读回观测。
    /// 快速连点时不更新 StatusText，避免额外 UI 重绘拖慢面板。
    /// </summary>
    private async Task InjectDigitAsync(int virtualKey)
    {
        try
        {
            var outcome = await _commitService.SendDirectDigitAsync(virtualKey);
            if (outcome.Success)
            {
                LastCommitTicks = NmCompat.TickCount64;
            }
            else
            {
                StatusText = $"数字未送达目标窗口：{outcome.Message}";
            }
        }
        catch (Exception ex)
        {
            StatusText = $"数字发送失败：{ex.Message}";
        }
    }

    /// <summary>
    /// 空格快通道：与数字键盘空格完全同一条路径——发虚拟键 0x20，不写剪贴板、不做读回观测。
    /// 所有"直接上屏一个空格"的场景统一走这里，连续按空格不会累积剪贴板写入 + UIA 查询开销。
    /// 这里只处理"空格作为字符被输入"；拼音 / 笔画 / 英文单词模式下空格用于"上屏候选"的语义不变。
    /// </summary>
    private async Task InjectSpaceAsync()
    {
        try
        {
            var outcome = await _commitService.SendDirectDigitAsync(0x20);
            if (outcome.Success)
            {
                LastCommitTicks = NmCompat.TickCount64;
            }
            else
            {
                StatusText = $"空格未送达目标窗口：{outcome.Message}";
            }
        }
        catch (Exception ex)
        {
            StatusText = $"空格发送失败：{ex.Message}";
        }
    }

    /// <summary>
    /// 英文模式快通道：字母 / 撇号 / 连字符用真实虚拟键直接上屏。
    /// 与数字面板一样不写剪贴板、不读回，快速连点也不会冲击 Java AWT。
    /// 成功时不更新 StatusText，避免额外 UI 重绘拖慢面板。
    /// </summary>
    private async Task InjectEnglishDirectAsync(int virtualKey, bool shift)
    {
        try
        {
            var outcome = await _commitService.SendDirectEnglishKeyAsync(virtualKey, shift);
            if (outcome.Success)
            {
                LastCommitTicks = NmCompat.TickCount64;
            }
            else
            {
                StatusText = $"英文按键未送达目标窗口：{outcome.Message}";
            }
        }
        catch (Exception ex)
        {
            StatusText = $"英文按键发送失败：{ex.Message}";
        }
    }

    /// <summary>
    /// 虚拟键盘标点：中文模式输出全角文本，英文模式输出半角并套用英文标点 / 空格规则。
    /// 符号页已按“中文页 / 英文页”分开，这两种情况都保持原样输出。
    /// </summary>
    private Task CommitPunctuationKey(VirtualKeyboardKey key)
    {
        // 常用符号面板是「所见即所得」的固定符号表：其中文符号始终按全角原样上屏，
        // 不随中 / 英模式转换成半角，也不套用英文标点自动补空格规则。
        // 仅普通字母键盘上的标点键才走英文半角管线。
        if (KeyboardFace == PadKeyboardFace.Symbols)
        {
            return CommitTextAsync(key.Text ?? key.Label, recordDictionary: false);
        }

        if (IsEnglishMode)
        {
            return CommitEnglishPunctuationAsync(key.Ascii ?? key.Text ?? key.Label);
        }

        return CommitSymbol(key.Text ?? key.Label);
    }

    /// <summary>九键拼音：数字直接进入编码（不做候选选择）。</summary>
    private void AppendT9Digit(string digit)
    {
        if (string.IsNullOrEmpty(digit) || InputCode.Length >= 24)
        {
            return;
        }

        InputCode += digit[0];
        RefreshPinyinCandidates();
    }

    /// <summary>
    /// 「分词」键拼音编码中插入音节分隔符。26 键直接追加 '，九键在数字串中插入 '；
    /// 已有分隔符结尾 / 无编码时不重复插入，返回 false 让键盘回退为 Shift。
    /// </summary>
    public bool InsertSegmentSeparator()
    {
        if (!IsPinyinMode || InputCode.Length == 0 || InputCode[^1] == '\'')
        {
            return false;
        }

        InputCode += "'";
        RefreshCodeCandidates();
        return true;
    }

    /// <summary>
    /// 刚切入英文态的极短时间内再次点到语言切换键时返回 true：
    /// 这通常是触摸 / 鼠标双通道的重复点击或连点确认，不应启动「单击回中文」判定。
    /// </summary>
    public bool ShouldIgnoreRapidLanguageToggle()
        => IsEnglishMode && InputModeTransitionPolicy.ShouldIgnoreRapidRepeatAfterEnteringEnglish(
            NmCompat.TickCount64 - _englishEnteredTicks);

    /// <summary>键盘上的“中/英”切换：拼音 ⇄ 英文符号。</summary>
    public void ToggleKeyboardLanguage()
    {
        if (InputMode == InputMode.EnglishSymbol)
        {
            SetInputMode(InputMode.Pinyin);
            StatusText = IsPinyinMode ? "已切回拼音" : StatusText;
        }
        else
        {
            SetInputMode(InputMode.EnglishSymbol);
            StatusText = "已切换到英文";
        }
    }

    /// <summary>26 键 ⇄ 9 键；选择写入 settings.json。</summary>
    public void SetPinyinKeyboardLayout(PinyinKeyboardLayoutMode mode)
    {
        if (PinyinKeyboardLayout == mode)
        {
            return;
        }

        PinyinKeyboardLayout = mode;

        // 26 键与 9 键的编码空间不同（字母 vs 数字），切换时清空未上屏编码避免无解。
        if (InputCode.Length > 0)
        {
            InputCode = string.Empty;
        }

        var settings = _settingsAccessor();
        settings.PinyinKeyboardLayout = mode;
        SettingsPersistRequested?.Invoke(this, EventArgs.Empty);

        StatusText = mode == PinyinKeyboardLayoutMode.T9Nine
            ? "已切换到九键拼音：2=abc … 9=wxyz，0 为空格"
            : "已切换到 26 键全拼";
    }

    /// <summary>
    /// 右下角拖拽同时改版面宽高：宽度决定键盘键宽 / 键高（自动匹配面板），
    /// 高度决定手写画布大小；两者都写回设置，改写后布局与窗口高度立即刷新。
    /// </summary>
    public void ResizePanel(double width, double height, bool persist = true)
    {
        var nextWidth = NmCompat.Clamp(
            Math.Round(width),
            VirtualKeyboardLayouts.MinimumPanelWidth,
            VirtualKeyboardLayouts.MaximumPanelWidth);
        var nextHeight = NmCompat.Clamp(
            Math.Round(height),
            VirtualKeyboardLayouts.MinimumPanelHeight,
            VirtualKeyboardLayouts.MaximumPanelHeight);

        var widthChanged = Math.Abs(nextWidth - PadWidth) >= 0.5;
        var heightChanged = Math.Abs(nextHeight - PadHeight) >= 0.5;
        if (!widthChanged && !heightChanged)
        {
            return;
        }

        // 拖动中先只改尺寸属性：窗口 Width/Height 与键盘会随绑定即时跟手，
        // 但不在这里落盘 —— 每次 DragDelta 同步写 settings.json 是拉伸卡顿的主因。
        if (widthChanged)
        {
            PadWidth = nextWidth;
        }

        if (heightChanged)
        {
            PadHeight = nextHeight;
        }

        var settings = _settingsAccessor();
        if (widthChanged)
        {
            settings.PadWidth = nextWidth;
        }

        if (heightChanged)
        {
            settings.PadHeight = nextHeight;
        }

        // 拖动结束（persist=true）才落盘一次；拖动过程（persist=false）跳过。
        if (persist)
        {
            SettingsPersistRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>拖动结束时把当前面板尺寸落盘一次（避免拖动中每帧写磁盘）。</summary>
    public void PersistPanelSize() => SettingsPersistRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>打开设置窗口（齿轮按钮，具体窗口由 App 打开，ViewModel 不引用 View）。</summary>
    [RelayCommand]
    private void OpenSettings() => SettingsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// 面板重新显示时刷新布局：保留用户上次使用的键盘面（数字 / 符号等二级面）。
    /// 键盘面重置只由模式切换（OnInputModeChanged）负责；这里再重置会把数字面打回
    /// 拼音主面，表现为「切到数字，焦点离开再点回来就变拼音」。
    /// </summary>
    private void ApplyCurrentModeLayout()
    {
        // 数字 / 符号二级面没有编码行，必须保持展开才可见；其余按模式偏好恢复。
        IsKeyboardVisible = (KeyboardFace is PadKeyboardFace.Numbers or PadKeyboardFace.Symbols)
            || ExpandedForMode(InputMode, _settingsAccessor());
        OnLayoutChanged();
    }

    /// <summary>供键盘钩子做同步放行判断的轻量状态快照（不能在这里做任何耗时操作）。</summary>
    public KeyboardHookState GetHookState(KeyboardHookMode mode, bool padVisible)
        => new(
            mode,
            padVisible,
            InputMode,
            HasCode,
            HasCandidates,
            Candidates.Count,
            PageCount,
            _settingsAccessor().PageKeys == PageKeys.CommaPeriod);

    /// <summary>九键编码：数字 + 分词键插入的撇号（如 94'26）。</summary>
    private static bool IsT9Code(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        foreach (var character in text)
        {
            if (character is not (>= '0' and <= '9') and not '\'')
            {
                return false;
            }
        }

        return true;
    }

    private bool HandleHandwritingKey(int virtualKey, bool control)
    {
        switch (virtualKey)
        {
            case 0x20: // Space：提交首选候选
                if (HasCandidates)
                {
                    _ = CommitCandidateAsync(Candidates[0]);
                    return true;
                }

                return false;

            case 0x0D: // Enter：有笔迹时识别，空板把回车留给目标窗口
                if (Strokes.Count == 0)
                {
                    return false;
                }

                _ = RecognizeCoreAsync();
                return true;

            case 0x08: // Backspace：撤销一笔；没有笔迹时留给目标窗口删除字符
                if (Strokes.Count == 0)
                {
                    return false;
                }

                Undo();
                return true;

            case 0x5A when control: // Ctrl+Z
                if (Strokes.Count == 0)
                {
                    return false;
                }

                Undo();
                return true;
        }

        if (TrySelectCandidateByDigit(virtualKey))
        {
            return true;
        }

        return false;
    }

    private bool HandlePinyinKey(int virtualKey, bool control, bool shift)
    {
        if (virtualKey is >= 0x41 and <= 0x5A && !control)
        {
            InputCode += char.ToLowerInvariant((char)('A' + (virtualKey - 0x41)));
            RefreshCodeCandidates();
            return true;
        }

        if (!shift && TrySelectCandidateByDigit(virtualKey))
        {
            return true;
        }

        switch (virtualKey)
        {
            case 0x08: // Backspace：没有编码时留给目标窗口删除字符
                if (!HasCode)
                {
                    return false;
                }

                RemoveLastCodeCharacter();
                return true;

            case 0x20: // Space
                if (HasCandidates)
                {
                    _ = CommitCandidateAsync(Candidates[0]);
                }
                else if (HasCode)
                {
                    _ = CommitTextAsync(InputCode);
                }
                else
                {
                    // 无编码无候选时空格作为字符上屏，走数字键盘同款快通道。
                    _ = InjectSpaceAsync();
                }

                return true;

            case 0x0D: // Enter：没有候选 / 编码时留给目标窗口
                if (HasCandidates)
                {
                    _ = CommitCandidateAsync(Candidates[0]);
                    return true;
                }

                if (HasCode)
                {
                    _ = CommitTextAsync(InputCode);
                    return true;
                }

                return false;

            case 0x25: // Left
            case 0xDB: // [
                if (!HasCandidates)
                {
                    return false;
                }

                PreviousPage();
                return true;

            case 0x27: // Right
            case 0xDD: // ]
                if (!HasCandidates)
                {
                    return false;
                }

                NextPage();
                return true;

            case 0xBC: // ,
            case 0xBE: // .
                if (_settingsAccessor().PageKeys == PageKeys.CommaPeriod && HasCandidates)
                {
                    if (virtualKey == 0xBC)
                    {
                        PreviousPage();
                    }
                    else
                    {
                        NextPage();
                    }

                    return true;
                }

                {
                    var punctuation = virtualKey == 0xBC
                        ? (shift ? '<' : ',')
                        : (shift ? '>' : '.');
                    CommitChinesePunctuation(punctuation, shift);
                    return true;
                }

            case 0xDE: // '
                InputCode += "'";
                RefreshCodeCandidates();
                return true;

            case 0x31 when shift: // !
                CommitChinesePunctuation('!', shift: true);
                return true;

            case 0x39 when shift: // (
                CommitChinesePunctuation('(', shift: true);
                return true;

            case 0x30 when shift: // )
                CommitChinesePunctuation(')', shift: true);
                return true;

            case 0xBA: // ; / :
                CommitChinesePunctuation(shift ? ':' : ';', shift);
                return true;

            case 0xBF: // / / ?
                CommitChinesePunctuation(shift ? '?' : '/', shift);
                return true;

            case 0x32 when shift: // @
                CommitChinesePunctuation('@', shift: true);
                return true;
        }

        return false;
    }

    private bool HandleEnglishKey(int virtualKey, bool control, bool shift, bool capsLock)
    {
        if (control)
        {
            // Ctrl 组合留给目标程序（Ctrl+C / Ctrl+V 等）。
            return false;
        }

        _englishCase.CapsLock = capsLock;

        if (virtualKey is >= 0x41 and <= 0x5A)
        {
            var upper = shift ^ capsLock;
            if (!IsEnglishWordMode)
            {
                // 默认「字母」模式：与数字面板一样直接上屏，不攒编码、不显示候选词。
                // 直接上屏用物理 Shift 状态即可；CapsLock 由目标系统自己处理，
                // 否则 CapsLock 打开时再补 Shift 会得到相反的大小写。
                _ = InjectEnglishDirectAsync(virtualKey, shift);
                return true;
            }

            // 「单词」模式：维持原有候选词管线，点候选再上屏。
            InputCode += (char)((upper ? 'A' : 'a') + (virtualKey - 0x41));
            SyncEnglishCase();
            RefreshEnglishCandidates();
            return true;
        }

        if (shift && TryGetShiftedDigitSymbol(virtualKey, out var shifted))
        {
            _ = CommitEnglishPunctuationAsync(shifted.ToString());
            return true;
        }

        if (!shift && TrySelectEnglishCandidateByDigit(virtualKey))
        {
            return true;
        }

        switch (virtualKey)
        {
            case 0x08: // Backspace
                if (InputCode.Length == 0)
                {
                    return false;
                }

                InputCode = InputCode[..^1];
                SyncEnglishCase();
                RefreshEnglishCandidates();
                return true;

            case 0x20: // Space
                CommitEnglishSpace();
                return true;

            case 0x0D: // Enter
                return CommitEnglishEnter();

            case 0xDE: // ' / "
                if (shift)
                {
                    _ = CommitEnglishPunctuationAsync("\"");
                }
                else
                {
                    AppendEnglishContinuation('\'', 0xDE);
                }

                return true;

            case 0xBD: // - / _
                if (shift)
                {
                    _ = CommitEnglishPunctuationAsync("_");
                }
                else
                {
                    AppendEnglishContinuation('-', 0xBD);
                }

                return true;

            case 0xBC: // , / <
                _ = CommitEnglishPunctuationAsync(shift ? "<" : ",");
                return true;

            case 0xBE: // . / >
                _ = CommitEnglishPunctuationAsync(shift ? ">" : ".");
                return true;

            case 0xBA: // ; / :
                _ = CommitEnglishPunctuationAsync(shift ? ":" : ";");
                return true;

            case 0xBF: // / / ?
                _ = CommitEnglishPunctuationAsync(shift ? "?" : "/");
                return true;

            case 0xDB: // [ / {
                _ = CommitEnglishPunctuationAsync(shift ? "{" : "[");
                return true;

            case 0xDD: // ] / }
                _ = CommitEnglishPunctuationAsync(shift ? "}" : "]");
                return true;

            case 0xDC: // \ / |
                _ = CommitEnglishPunctuationAsync(shift ? "|" : "\\");
                return true;

            case 0xC0: // ` / ~
                _ = CommitEnglishPunctuationAsync(shift ? "~" : "`");
                return true;

            case 0xBB: // = / +
                _ = CommitEnglishPunctuationAsync(shift ? "+" : "=");
                return true;
        }

        return false;
    }

    private static bool TryGetShiftedDigitSymbol(int virtualKey, out char symbol)
    {
        symbol = virtualKey switch
        {
            0x31 => '!',
            0x32 => '@',
            0x33 => '#',
            0x34 => '$',
            0x35 => '%',
            0x36 => '^',
            0x37 => '&',
            0x38 => '*',
            0x39 => '(',
            0x30 => ')',
            _ => '\0',
        };

        return symbol != '\0';
    }

    /// <summary>
    /// 撇号 / 连字符：字母模式直接上屏；单词模式留在编码里，不打断补全。
    /// </summary>
    private void AppendEnglishContinuation(char character, int virtualKey)
    {
        if (!IsEnglishWordMode)
        {
            _ = InjectEnglishDirectAsync(virtualKey, shift: false);
            return;
        }

        InputCode += character;
        RefreshEnglishCandidates();
    }

    /// <summary>按当前编码重放大小写状态，保证退格后仍与用户输入一致。</summary>
    private void SyncEnglishCase()
    {
        _englishCase.ResetWord();
        foreach (var character in InputCode)
        {
            if (char.IsLetter(character))
            {
                _englishCase.AppendLetter(char.IsUpper(character));
            }
        }
    }

    private bool TrySelectEnglishCandidateByDigit(int virtualKey)
    {
        var index = virtualKey switch
        {
            >= 0x31 and <= 0x39 => virtualKey - 0x31,
            0x30 when Candidates.Count > 9 => 9,
            _ => -1,
        };

        if (index < 0 || index >= Candidates.Count)
        {
            return false;
        }

        _ = CommitEnglishCandidateAsync(Candidates[index], appendSpace: true);
        return true;
    }

    private void CommitEnglishSpace()
    {
        if (HasCandidates)
        {
            _ = CommitEnglishCandidateAsync(Candidates[0], appendSpace: true);
        }
        else if (InputCode.Length > 0)
        {
            _ = CommitEnglishRawAsync(appendSpace: true);
        }
        else
        {
            // 没有待替换的字母时，空格也走快通道：与数字面板一致，不写剪贴板。
            _ = InjectSpaceAsync();
        }
    }

    private bool CommitEnglishEnter()
    {
        if (HasCandidates)
        {
            _ = CommitEnglishCandidateAsync(Candidates[0], appendSpace: true);
            return true;
        }

        if (InputCode.Length > 0)
        {
            _ = CommitEnglishRawAsync(appendSpace: false);
            return true;
        }

        // 没有编码时把回车留给目标窗口。
        return false;
    }

    private bool HandleStrokeKey(int virtualKey, bool shift)
    {
        if (virtualKey is >= 0x41 and <= 0x5A) // 笔画模式吞掉字母，避免误输入到目标窗口
        {
            return true;
        }

        if (virtualKey is >= 0x31 and <= 0x35) // 1..5
        {
            InputCode += (char)('0' + (virtualKey - 0x30));
            RefreshCodeCandidates();
            return true;
        }

        switch (virtualKey)
        {
            case 0x30: // 0 作为通配
            case 0x6A: // 小键盘 *
            case 0x38 when shift: // Shift+8 = *
            case 0xBF when shift: // ?
                InputCode += "*";
                RefreshCodeCandidates();
                return true;

            case 0x08:
                if (!HasCode)
                {
                    return false;
                }

                RemoveLastCodeCharacter();
                return true;

            case 0x20:
                if (HasCandidates)
                {
                    _ = CommitCandidateAsync(Candidates[0]);
                }
                else if (HasCode)
                {
                    _ = CommitTextAsync(InputCode);
                }
                else
                {
                    // 无编码 / 无候选时也要上屏一个空格，不能吞掉按键；走数字键盘同款快通道。
                    _ = InjectSpaceAsync();
                }

                return true;

            case 0x0D:
                if (!HasCandidates)
                {
                    return false;
                }

                _ = CommitCandidateAsync(Candidates[0]);
                return true;

            case 0x25:
            case 0xDB:
                if (!HasCandidates)
                {
                    return false;
                }

                PreviousPage();
                return true;

            case 0x27:
            case 0xDD:
                if (!HasCandidates)
                {
                    return false;
                }

                NextPage();
                return true;

            case 0xBC:
            case 0xBE:
                if (_settingsAccessor().PageKeys == PageKeys.CommaPeriod && HasCandidates)
                {
                    if (virtualKey == 0xBC)
                    {
                        PreviousPage();
                    }
                    else
                    {
                        NextPage();
                    }

                    return true;
                }

                var punctuation = virtualKey == 0xBC
                    ? (shift ? '<' : ',')
                    : (shift ? '>' : '.');
                CommitChinesePunctuation(punctuation, shift);
                return true;
        }

        return false;
    }

    /// <summary>
    /// 五笔画「组词」键：参考多文输入法的词组键——写完第一个字的前若干笔画后按一下，
    /// 再写第二个字的笔画，候选区按两段拼接查词组。它是一次性分隔符：上屏 / 清空 / 退格
    /// 删掉分隔符后即退出，不存在需要再按一次关闭的开关状态。
    /// </summary>
    private bool StartStrokeGroupWord()
    {
        if (InputMode != InputMode.Stroke)
        {
            return false;
        }

        if (InputCode.Length == 0)
        {
            StatusText = "请先写第一个字的笔画，再按组词";
            return true;
        }

        if (InputCode.Contains('\''))
        {
            StatusText = "已在组词：继续写第二个字，选字或清空后自动结束";
            return true;
        }

        InputCode += '\'';
        RefreshCodeCandidates();
        StatusText = HasCandidates
            ? "已分隔：继续写第二个字，选字后自动结束"
            : "没有匹配的词组，可继续写第二个字或按重输";
        return true;
    }

    private bool TrySelectCandidateByDigit(int virtualKey)
    {
        if (virtualKey is >= 0x31 and <= 0x39)
        {
            var index = virtualKey - 0x31;
            if (index < Candidates.Count)
            {
                _ = CommitCandidateAsync(Candidates[index]);
                return true;
            }

            return HasCandidates;
        }

        if (virtualKey == 0x30 && Candidates.Count > 9)
        {
            _ = CommitCandidateAsync(Candidates[9]);
            return true;
        }

        return false;
    }

    private void CommitChinesePunctuation(char ascii, bool shift)
    {
        var text = PunctuationService.ToChinese(ascii);
        if (text is null)
        {
            return;
        }

        _ = CommitTextAsync(text);
    }

    private void RemoveLastCodeCharacter()
    {
        if (InputCode.Length == 0)
        {
            return;
        }

        InputCode = InputCode[..^1];
        RefreshCodeCandidates();
    }

    private void ClearCodeInternal(bool clearCandidates = true)
    {
        InputCode = string.Empty;
        CodeDisplay = string.Empty;
        PageIndex = 0;
        PageCount = 0;
        _englishCase.ResetWord();
        _associationChar = null;
        // 与 ClearStrokesInternal 成对调用时，候选池与候选面板已清过一次，
        // 不再重复清空 + 发 3 条属性通知，避免每次上屏触发两轮候选条布局。
        if (clearCandidates)
        {
            ClearCandidatePool();
        }
    }

    private void ClearCandidatePool()
    {
        _candidatePool.Clear();
        Candidates.Clear();
        HasCandidates = false;
        RefreshCandidatePanel();
    }

    private void RefreshCodeCandidates()
    {
        // 数字 / 符号是直接上屏的二级面板，没有编码与候选词；
        // 词库加载完成后只刷新当前面板提示，不能被拼音 / 笔画 / 英文提示覆盖。
        if (KeyboardFace is PadKeyboardFace.Numbers or PadKeyboardFace.Symbols)
        {
            StatusText = StatusMessageForMode();
            return;
        }

        if (InputMode == InputMode.Pinyin)
        {
            RefreshPinyinCandidates();
        }
        else if (InputMode == InputMode.Stroke)
        {
            RefreshStrokeCandidates();
        }
        else if (InputMode == InputMode.EnglishSymbol)
        {
            RefreshEnglishCandidates();
        }
    }

    private void RefreshPinyinCandidates()
    {
        if (_pinyinEngine is null)
        {
            _candidatePool.Clear();
            Candidates.Clear();
            HasCandidates = false;
            // 键盘随时可切、编码照常显示；只有用户真的开始输入时才提示等待词库。
            CodeDisplay = InputCode;
            StatusText = InputCode.Length > 0 ? "拼音词库加载中，请稍等" : PinyinHint;
            return;
        }

        // 九键（T9）：数字串先做多对多音节展开，再走同一套词库排序。
        // 含撇号时走「分词」强制音节边界（94'26 → xi'an → 西安）。
        if (UsesT9Layout && _t9Engine is not null && IsT9Code(InputCode))
        {
            var t9 = InputCode.Contains('\'')
                ? _t9Engine.QueryWithBreaks(InputCode, 400)
                : _t9Engine.Query(InputCode, 400);
            CodeDisplay = t9.CodeDisplay;
            _candidatePool.Clear();
            for (var index = 0; index < t9.Candidates.Count; index++)
            {
                var candidate = t9.Candidates[index];
                _candidatePool.Add(new RecognitionCandidate(candidate.Text, candidate.Score, "t9") { Rank = index + 1 });
            }

            SetPage(0);
            StatusText = HasCandidates ? string.Empty : (InputCode.Length > 0 ? t9.Hint : PinyinHint);
            return;
        }

        var result = _pinyinEngine.Query(InputCode, 400);
        CodeDisplay = result.CodeDisplay;
        _candidatePool.Clear();
        for (var index = 0; index < result.Candidates.Count; index++)
        {
            var candidate = result.Candidates[index];
            _candidatePool.Add(new RecognitionCandidate(candidate.Text, candidate.Score, "pinyin") { Rank = index + 1 });
        }

        SetPage(0);
        StatusText = HasCandidates ? string.Empty : result.Hint;
    }

    private void RefreshStrokeCandidates()
    {
        if (_strokeEngine is null)
        {
            _candidatePool.Clear();
            Candidates.Clear();
            HasCandidates = false;
            CodeDisplay = InputCode;
            StatusText = InputCode.Length > 0 ? "笔画码表加载中，请稍等" : StrokeHint;
            return;
        }

        var result = _strokeEngine.Query(InputCode, 400);
        CodeDisplay = result.CodeDisplay;
        // 组词分隔符对查询透明（StrokeEngine.Normalize 会剔除），但编码行要看得见两段边界。
        if (InputCode.Contains('\''))
        {
            CodeDisplay = InputCode;
        }

        _candidatePool.Clear();
        for (var index = 0; index < result.Candidates.Count; index++)
        {
            var candidate = result.Candidates[index];
            _candidatePool.Add(new RecognitionCandidate(candidate.Text, candidate.Score, "stroke") { Rank = index + 1 });
        }

        SetPage(0);
        StatusText = HasCandidates ? string.Empty : result.Hint;
    }

    private void RefreshEnglishCandidates()
    {
        CodeDisplay = InputCode;

        // 字母模式不攒编码、不查英文词库：只显示与「小写 / 大写」键一致的提示。
        // 「输入英文，例如 hel → hello」属于单词模式提示，不能出现在字母模式。
        if (!IsEnglishWordMode)
        {
            ClearCandidatePool();
            PageCount = 0;
            PageIndex = 0;
            StatusText = EnglishLetterHint;
            return;
        }

        if (_englishEngine is null)
        {
            _candidatePool.Clear();
            Candidates.Clear();
            HasCandidates = false;
            PageCount = 0;
            PageIndex = 0;
            StatusText = InputCode.Length > 0
                ? "英文词库加载中，请稍等"
                : "英文词库正在加载…（仍可直接输入，空格上屏）";
            return;
        }

        var options = new EnglishInputOptions(
            _englishCompletionEnabled,
            _englishSuggestionCount,
            _englishAutoCorrect,
            _englishSentenceCapitalization);
        var result = _englishEngine.Query(InputCode, options, _englishSuggestionCount);

        _candidatePool.Clear();
        for (var index = 0; index < result.Candidates.Count; index++)
        {
            var candidate = result.Candidates[index];
            // 候选统一套用大小写状态，界面看到的就是最终上屏形态。
            var text = _englishCase.Apply(candidate.Text);
            _candidatePool.Add(new RecognitionCandidate(
                text,
                candidate.Score,
                result.IsCorrection ? "english-correct" : "english")
            {
                Rank = index + 1,
            });
        }

        SetPage(0, _englishSuggestionCount);
        StatusText = HasCandidates
            ? (result.IsCorrection ? "拼写建议：" : string.Empty)
            : result.Hint;

        if (!HasCandidates && InputCode.Length > 0)
        {
            // 字母越打越多后词库不再给出候选：清空的是“用于筛选候选的缓冲”，
            // 已经直接上屏的字母保留在目标里，下一次按键从空缓冲重新开始筛选。
            InputCode = string.Empty;
            CodeDisplay = string.Empty;
            _englishCase.ResetWord();
            StatusText = "候选已清空，可重新输入字母";
        }
    }

    /// <summary>
    /// 中文联想：上屏一个汉字后，按该字查词库里的多字词填入候选池。
    /// 候选 Text 存后续部分、DisplayText 显示完整词组（如「中国」），点选直接上屏后续部分。
    /// 仅普通中文上屏触发；语音、符号、英文等 recordDictionary=false 的场景不触发。
    /// </summary>
    private void TryFillAssociation(string committedText, bool recordDictionary)
    {
        _associationChar = null;
        if (!recordDictionary || string.IsNullOrEmpty(committedText))
        {
            return;
        }

        if (InputMode is not (InputMode.Pinyin or InputMode.Stroke or InputMode.Handwriting))
        {
            return;
        }

        if (!_settingsAccessor().ChineseAssociation)
        {
            return;
        }

        // 取最后一个汉字作为联想首字。
        var firstChar = '\0';
        for (var i = committedText.Length - 1; i >= 0; i--)
        {
            if (committedText[i] >= '\u4E00' && committedText[i] <= '\u9FFF')
            {
                firstChar = committedText[i];
                break;
            }
        }

        if (firstChar == '\0')
        {
            return;
        }

        var lexicon = _pinyinLexicon ?? PinyinLexicon.Instance;
        var words = lexicon.QueryAssociations(firstChar, NmCompat.Clamp(_pageSize, 1, 20));
        if (words.Count == 0)
        {
            return;
        }

        _associationChar = firstChar;
        _candidatePool.Clear();
        _candidatePanelPage = 0;
        for (var index = 0; index < words.Count; index++)
        {
            var fullWord = words[index];
            // Text 只存待上屏的后续部分（首字已上屏）；DisplayText 显示完整词组。
            var remaining = fullWord.Length > 1 ? fullWord[1..] : fullWord;
            _candidatePool.Add(new RecognitionCandidate(remaining, 1d - (index * 0.01d), "association")
            {
                Rank = index + 1,
                DisplayText = fullWord,
            });
        }

        CodeDisplay = string.Empty;
        SetPage(0);
        StatusText = $"联想「{firstChar}」：点选续接，Esc 清空";
    }

    private void SetPage(int pageIndex, int? pageSize = null)
    {
        var size = NmCompat.Clamp(pageSize ?? _pageSize, 1, 20);
        var items = CandidatePager.Slice(_candidatePool, pageIndex, size, out var pageCount);
        PageCount = pageCount;
        PageIndex = CandidatePager.ClampPage(pageIndex, pageCount);

        Candidates.Clear();
        foreach (var item in items)
        {
            Candidates.Add(item);
        }

        HasCandidates = Candidates.Count > 0;
        RefreshCandidatePanel();
    }

    /// <summary>把候选池按 6×5 分页装进展开面板。</summary>
    private void RefreshCandidatePanel()
    {
        _candidatePanelPage = NmCompat.Clamp(_candidatePanelPage, 0, CandidatePanelPageCount - 1);
        var items = CandidatePager.Slice(
            _candidatePool,
            _candidatePanelPage,
            CandidatePanelPageSize,
            out _);

        CandidatePanelCandidates.Clear();
        foreach (var item in items)
        {
            CandidatePanelCandidates.Add(item);
        }

        OnPropertyChanged(nameof(CandidatePanelCandidates));
        OnPropertyChanged(nameof(CanCandidatePanelNext));
        OnPropertyChanged(nameof(CandidatePanelPageIndicator));
    }

    private string StatusMessageForMode()
        => KeyboardFace switch
        {
            PadKeyboardFace.Numbers => NumbersHint,
            PadKeyboardFace.Symbols => SymbolsHint,
            _ => InputMode switch
            {
                InputMode.Pinyin => PinyinHint,
                InputMode.Stroke => StrokeHint,
                InputMode.EnglishSymbol => IsEnglishWordMode
                    ? "单词模式：输入字母，点候选上屏"
                    : EnglishLetterHint,
                // 手写面板按多文参考图复刻后候选条很窄：这里只放短提示，
                // 冗长的引擎就绪信息放到 ToolTip（RecognizerName），不再挤占候选位。
                InputMode.Handwriting => HandwritingIdleHint,
                _ => _availabilityMessage ?? IdleHint,
            },
        };

    private void RebuildPinyinEngine()
    {
        _pinyinEngine = _pinyinLexicon is null
            ? null
            : new PinyinEngine(_pinyinLexicon, _settingsAccessor().FuzzyPinyin, _userDictionary);
        _t9Engine = _pinyinEngine is null || _pinyinLexicon is null
            ? null
            : new T9PinyinEngine(_pinyinEngine, _pinyinLexicon.SyllableFrequencies);
    }

    private void RebuildEnglishEngine()
    {
        _englishEngine = _englishLexicon is null
            ? null
            : new EnglishEngine(_englishLexicon, _englishDictionary);
    }

    /// <summary>
    /// 手写模式侧栏「删除」：有笔迹时撤销一笔，无笔迹时退格删除目标文本框已上屏的字符。
    /// 与其它输入模式的虚拟退格键走同一条兜底管线。
    /// </summary>
    [RelayCommand]
    private void PadBackspace()
    {
        SendKeyIfUnhandled(0x08, HandleKey(0x08, control: false, shift: false));
    }

    /// <summary>
    /// 手写模式侧栏「回车」：优先上屏候选；没有候选但有笔迹时识别；
    /// 两者都没有时把回车发给目标窗口（换行 / 确认），与其它输入模式一致。
    /// </summary>
    [RelayCommand]
    private Task PadEnter()
    {
        var text = Candidates.FirstOrDefault()?.Text;
        if (!string.IsNullOrWhiteSpace(text))
        {
            return CommitTextAsync(text);
        }

        SendKeyIfUnhandled(0x0D, HandleKey(0x0D, control: false, shift: false));
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void Undo()
    {
        if (Strokes.Count == 0)
        {
            StatusText = "没有可撤销的笔迹";
            return;
        }

        Strokes.RemoveAt(Strokes.Count - 1);
        ClearCandidatePool();
        _lastInputTimestampMs = NmCompat.TickCount64;
        StatusText = "已撤销一笔";
        ScheduleAutoRecognize();
    }

    [RelayCommand]
    private void Clear()
    {
        ClearStrokesInternal();
        ClearCodeInternal(clearCandidates: false);
        StatusText = StatusMessageForMode();
    }

    [RelayCommand]
    private void ToggleMode()
    {
        WritingMode = WritingMode == WritingMode.SingleCharacter ? WritingMode.Continuous : WritingMode.SingleCharacter;
        StatusText = WritingMode == WritingMode.SingleCharacter ? "已切换到单字模式" : "已切换到连续书写模式";
    }

    [RelayCommand]
    private void SelectMode(InputMode mode)
    {
        // 顶栏第一页签在英文态复用：英文 → 数字/符号二级面时它仍显示「英文」，
        // 点它应恢复英文主面，不能直接切回拼音把英文/单词状态丢掉。
        if (mode == InputMode.Pinyin)
        {
            mode = InputModeTransitionPolicy.ResolveFirstModeTabTarget(InputMode, IsFirstModeTabActive);
        }

        // 显式点顶栏页签后，「返回」不再视为从手写面板进入二级键盘。
        _secondaryFromHandwriting = false;

        // 顶栏页签切换：即使 InputMode 没变，也要把键盘面恢复成该模式的主面。
        // 典型场景：在笔画模式点「数字」进入数字面（InputMode 仍是 Stroke），
        // 再点「笔画」时 SetInputMode 会因为 InputMode 相同提前返回，
        // 若不在这里显式恢复 face，键盘就卡在数字面板、数字页签仍高亮，
        // 表现为「虚拟键盘不生效 / 切不回去」。
        SetInputMode(mode);

        var expectedFace = FaceForMode(mode);
        if (KeyboardFace != expectedFace)
        {
            KeyboardFace = expectedFace;
        }

        _faceBeforeSecondary = expectedFace;

        if (mode != InputMode.Handwriting)
        {
            IsKeyboardVisible = true;
        }
    }

    /// <summary>顶栏「数字」页签：切到拼音输入并把键盘面设为数字面板。</summary>
    [RelayCommand]
    private void SelectNumbers()
    {
        var fromHandwriting = IsHandwritingMode;
        if (fromHandwriting)
        {
            SetInputMode(InputMode.Pinyin);
            // 必须在 SetInputMode 之后标记：切模式会清掉旧的来源标记。
            _secondaryFromHandwriting = true;
        }

        SetKeyboardFace(PadKeyboardFace.Numbers);
        IsKeyboardVisible = true;
    }

    /// <summary>顶栏「计算器」：打开 Windows 系统计算器。</summary>
    [RelayCommand]
    private void OpenCalculator()
    {
        try
        {
            Process.Start(new ProcessStartInfo("calc.exe") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "LitheTouch", "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] OpenCalculator failed: {ex.Message}\n");
        }
    }

    /// <summary>顶部分类导航：只切符号分组，并把组内页码重置到第 1 页。</summary>
    [RelayCommand]
    private void SelectSymbolCategory(int index)
    {
        SymbolPageIndex = NmCompat.Clamp(index, 0, VirtualKeyboardLayouts.SymbolPageCount - 1);
        SymbolSubPageIndex = 0;
    }

    /// <summary>符号面板底部 ◀▶：只在当前分类内翻页，绝不切换顶部分类。</summary>
    [RelayCommand]
    private void StepSymbolPage(int delta)
    {
        SymbolSubPageIndex = NmCompat.Clamp(
            SymbolSubPageIndex + delta,
            0,
            VirtualKeyboardLayouts.SymbolPageCountOf(SymbolPageIndex) - 1);
    }

    partial void OnSymbolPageIndexChanged(int value)
    {
        OnPropertyChanged(nameof(SymbolPageCategoryLabel));
        for (var i = 0; i < SymbolCategories.Count; i++)
        {
            SymbolCategories[i].IsSelected = i == value;
        }
    }

    partial void OnSymbolSubPageIndexChanged(int value)
    {
        OnPropertyChanged(nameof(SymbolPageCategoryLabel));
    }

    public string SymbolPageCategoryLabel => SymbolPageIndex >= 0 && SymbolPageIndex < SymbolCategories.Count
        ? $"{SymbolCategories[SymbolPageIndex].Text} {SymbolSubPageIndex + 1}/{VirtualKeyboardLayouts.SymbolPageCountOf(SymbolPageIndex)}"
        : string.Empty;

    [RelayCommand]
    private void PreviousPage()
    {
        if (CanPreviousPage)
        {
            SetPage(PageIndex - 1);
        }
    }

    [RelayCommand]
    private void NextPage()
    {
        if (CanNextPage)
        {
            SetPage(PageIndex + 1);
        }
    }

    [RelayCommand]
    private void ClearCode()
    {
        // 候选行 X 与候选面板「清空」都应同时清掉笔迹和已输入编码：
        // 只清编码会让下方笔迹残留，用户需要再点一次「重写」，体验不一致。
        ClearStrokesInternal();
        ClearCodeInternal(clearCandidates: false);
        StatusText = StatusMessageForMode();
        IsCandidatePanelOpen = false;
    }

    /// <summary>候选行 ▾：展开 / 收起候选词面板。</summary>
    [RelayCommand]
    private void ToggleCandidatePanel()
    {
        if (IsCandidatePanelOpen)
        {
            IsCandidatePanelOpen = false;
            return;
        }

        if (_candidatePool.Count == 0)
        {
            // 无候选时给出明确反馈，避免用户分不清「没有候选」与「触摸没响应」。
            StatusText = "暂无候选词可展开";
            return;
        }

        _candidatePanelPage = 0;
        RefreshCandidatePanel();
        IsCandidatePanelOpen = true;
    }

    [RelayCommand]
    private void CloseCandidatePanel() => IsCandidatePanelOpen = false;

    [RelayCommand]
    private void NextCandidatePanelPage()
    {
        if (!CanCandidatePanelNext)
        {
            return;
        }

        _candidatePanelPage++;
        RefreshCandidatePanel();
    }

    [RelayCommand]
    private Task CommitSymbol(string? symbol)
    {
        if (string.IsNullOrEmpty(symbol))
        {
            return Task.CompletedTask;
        }

        return IsEnglishMode ? CommitEnglishPunctuationAsync(symbol) : CommitTextAsync(symbol);
    }

    /// <summary>手写面板「中文·英」键：拼音 ⇄ 英文模式切换。</summary>
    [RelayCommand]
    private void ToggleLanguage() => ToggleKeyboardLanguage();

    /// <summary>手写面板「符号」键：切到拼音并展开标点面板。</summary>
    [RelayCommand]
    private void ShowSymbols()
    {
        var fromHandwriting = IsHandwritingMode;
        if (fromHandwriting)
        {
            SetInputMode(InputMode.Pinyin);
            _secondaryFromHandwriting = true;
        }

        SetKeyboardFace(PadKeyboardFace.Symbols);
        IsKeyboardVisible = true;
    }

    [RelayCommand]
    private void Hide() => HideRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private async Task CommitSpeechReviewAsync()
    {
        var text = SpeechReviewText?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            StatusText = "语音结果为空，没有可上屏的内容";
            return;
        }

        ClearSpeechReviewState();
        await CommitTextAsync(text, recordDictionary: false);
    }

    [RelayCommand]
    private void CancelSpeechReview()
    {
        ClearSpeechReviewState();
        ClearCandidatePool();
        StatusText = "已取消语音结果";
    }

    [RelayCommand]
    private async Task CommitCandidateAsync(RecognitionCandidate? candidate)
    {
        IsCandidatePanelOpen = false;

        // 语音候选（整段 / 分句）不受当前输入模式影响，始终按中文文本直接上屏。
        if (candidate?.Source == "speech")
        {
            if (await CommitTextAsync(candidate.Text, recordDictionary: false) && HasSpeechReview)
            {
                ClearSpeechReviewState();
            }

            return;
        }

        if (IsEnglishMode)
        {
            await CommitEnglishCandidateAsync(candidate, appendSpace: true);
            return;
        }

        var text = candidate?.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            text = Candidates.FirstOrDefault()?.Text;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            StatusText = "没有可上屏的候选字";
            return;
        }

        var userPinyin = InputMode is InputMode.Pinyin or InputMode.Stroke && CodeDisplay.Length > 0
            ? CodeDisplay.Replace("'", " ")
            : null;

        if (await CommitTextAsync(text, userPinyin) && HasSpeechReview)
        {
            ClearSpeechReviewState();
        }
    }

    private async Task CommitEnglishCandidateAsync(RecognitionCandidate? candidate, bool appendSpace)
    {
        // 语音评审候选即使出现在英文模式下，也按原文直接上屏。
        if (candidate?.Source == "speech")
        {
            if (await CommitTextAsync(candidate.Text, recordDictionary: false) && HasSpeechReview)
            {
                ClearSpeechReviewState();
            }

            return;
        }

        var text = candidate?.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            text = Candidates.FirstOrDefault()?.Text;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            StatusText = "没有可上屏的英文候选";
            return;
        }

        var payload = appendSpace
            ? _englishCase.Apply(text.ToLowerInvariant()) + " "
            : _englishCase.Apply(text.ToLowerInvariant());
        if (await CommitTextAsync(payload))
        {
            _englishCase.NotifyCommitted(payload);
            RecordEnglishWord(text);
        }
    }

    private async Task CommitEnglishRawAsync(bool appendSpace)
    {
        var typed = _englishCase.ApplyToTyped(InputCode);
        if (string.IsNullOrEmpty(typed))
        {
            return;
        }

        var payload = appendSpace ? typed + " " : typed;
        if (await CommitTextAsync(payload))
        {
            _englishCase.NotifyCommitted(payload);
            RecordEnglishWord(typed);
        }
    }

    /// <summary>
    /// 提交英文标点。若当前有编码，先按候选/原文把单词补上，再紧贴标点输出，
    /// 避免出现 "hello ," 这样的空格错位。
    /// </summary>
    private async Task CommitEnglishPunctuationAsync(string symbol)
    {
        var last = symbol.Length == 0 ? '\0' : symbol[^1];
        var needsSpace = EnglishPunctuation.AddsTrailingSpace(last)
            || (symbol == "\"" && InputCode.Length > 0);
        var trailing = needsSpace ? " " : string.Empty;

        if (InputCode.Length > 0)
        {
            var word = HasCandidates
                ? _englishCase.Apply(Candidates[0].Text.ToLowerInvariant())
                : _englishCase.ApplyToTyped(InputCode);
            if (string.IsNullOrEmpty(word))
            {
                word = InputCode;
            }

            var text = word + symbol + trailing;
            if (await CommitTextAsync(text))
            {
                _englishCase.NotifyCommitted(text);
                RecordEnglishWord(word);
            }

            return;
        }

        var punctuation = symbol + trailing;
        if (await CommitTextAsync(punctuation))
        {
            _englishCase.NotifyCommitted(punctuation);
        }
    }

    private void RecordEnglishWord(string? word)
    {
        if (_englishDictionary is null || string.IsNullOrWhiteSpace(word))
        {
            return;
        }

        var normalized = word.Trim().ToLowerInvariant();
        if (!EnglishLexicon.IsValidWord(normalized))
        {
            return;
        }

        _englishDictionary.RecordCommit(normalized);
        ScheduleDictionarySave(english: true);
    }

    private async Task RecognizeCoreAsync()
    {
        if (Strokes.Count == 0)
        {
            StatusText = "手写板是空的，先写一笔";
            return;
        }

        // 正在识别时不排队：新笔画已经通过 CancelRecognition 作废旧任务。
        if (_recognitionThrottle.IsBusy)
        {
            return;
        }

        CancelRecognition();

        var ticket = _recognitionThrottle.Begin();
        _recognitionCts = new CancellationTokenSource();
        var token = _recognitionCts.Token;

        var settings = _settingsAccessor();
        var strokeCount = Strokes.Count;
        var pointCount = 0;
        foreach (var stroke in Strokes)
        {
            pointCount += stroke.Points.Count;
        }

        var request = new RecognitionRequest(Strokes.ToArray(), WritingMode, settings.CandidateCount);
        var stopwatch = Stopwatch.StartNew();

        IsRecognizing = true;
        StatusText = "识别中…";

        try
        {
            // Tablet PC 的 RecognizerContext 是 STA COM 对象，识别留在 UI 线程执行；
            // 主程序侧的 await 仍保留取消/防抖语义，备用 OCR 后端才可能真正切到线程池。
            var result = await _recognizer.RecognizeAsync(request, token);

            if (token.IsCancellationRequested || !_recognitionThrottle.IsCurrent(ticket))
            {
                return;
            }

            // 手写识别结果同时写入候选池，否则 ▾ 展开面板时 _candidatePool 为空，点击无效果。
            ClearCandidatePool();
            for (var index = 0; index < result.Candidates.Count; index++)
            {
                // Rank 是 init-only，用 with 生成带序号的副本，候选条与展开面板共用同一对象。
                var candidate = result.Candidates[index] with { Rank = index + 1 };
                _candidatePool.Add(candidate);
                Candidates.Add(candidate);
            }

            PageCount = 0;
            PageIndex = 0;
            HasCandidates = Candidates.Count > 0;
            RefreshCandidatePanel();
            StatusText = HasCandidates ? string.Empty : result.Message ?? "没有识别结果，请调整笔迹后重试";
        }
        catch (OperationCanceledException)
        {
            // 用户继续书写或隐藏面板导致取消，属于正常流程。
            return;
        }
        catch (Exception ex)
        {
            if (!_recognitionThrottle.IsCurrent(ticket))
            {
                return;
            }

            ClearCandidatePool();
            StatusText = $"识别失败：{ex.Message}";
        }
        finally
        {
            stopwatch.Stop();
            var current = _recognitionThrottle.IsCurrent(ticket);
            _recognitionThrottle.Complete(ticket);

            if (ticket == _recognitionThrottle.Generation)
            {
                IsRecognizing = false;
            }

            if (settings.LogRecognitionTiming)
            {
                // 被取消（current=false）说明用户写得比识别快，这条日志能直接看出来。
                DiagnosticLog?.Invoke(
                    $"[recognize] ticket={ticket} current={current} strokes={strokeCount} points={pointCount} " +
                    $"candidates={Candidates.Count} elapsed={stopwatch.ElapsedMilliseconds}ms");
            }
        }
    }

    private async Task<bool> CommitTextAsync(string text, string? userPinyin = null, bool recordDictionary = true)
    {
        var settings = _settingsAccessor();

        // 上屏一开始就标记：注入过程会短暂改变焦点，收起判断在整个上屏窗口内都要抑制。
        // 若只在成功后标记，上屏进行中的焦点跳变会抢先把面板关掉，注入就发错目标了。
        LastCommitTicks = NmCompat.TickCount64;

        try
        {
            var outcome = await _commitService.CommitAsync(text, settings.InjectionMethod);

            if (outcome.Success)
            {
                if (recordDictionary && _userDictionary is not null && InputMode is InputMode.Pinyin or InputMode.Stroke)
                {
                    _userDictionary.RecordCommit(text, userPinyin);
                    ScheduleDictionarySave(user: true);
                }

                ClearStrokesInternal();
                ClearCodeInternal(clearCandidates: false);
                RefreshTargetHint();
                StatusText = $"已上屏：{text}";
                // 中文联想：上屏一个字后给出以它开头的词组候选（仅普通中文上屏，跳过语音/符号）。
                TryFillAssociation(text, recordDictionary);
                return true;
            }

            StatusText = $"上屏失败：{outcome.Message}";
            return false;
        }
        catch (Exception ex)
        {
            StatusText = $"上屏失败：{ex.Message}";
            return false;
        }
    }

    /// <summary>标记词库有改动，重置 1.5 秒防抖窗口；落盘在空闲时一次性完成。</summary>
    private void ScheduleDictionarySave(bool user = false, bool english = false)
    {
        _userDictionaryDirty |= user;
        _englishDictionaryDirty |= english;
        if (!_userDictionaryDirty && !_englishDictionaryDirty)
        {
            return;
        }

        if (_dictionarySaveTimer is null)
        {
            _dictionarySaveTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(DictionarySaveDelayMs),
            };
            _dictionarySaveTimer.Tick += (_, _) => FlushDictionaries();
        }

        _dictionarySaveTimer.Stop();
        _dictionarySaveTimer.Start();
    }

    /// <summary>把防抖中的用户词库立即落盘（收起面板 / 退出时调用）。</summary>
    public void FlushDictionaries()
    {
        _dictionarySaveTimer?.Stop();
        var user = _userDictionaryDirty;
        var english = _englishDictionaryDirty;
        _userDictionaryDirty = false;
        _englishDictionaryDirty = false;

        if (user && _userDictionary is not null
            && !_userDictionary.Save() && _userDictionary.LastError is not null)
        {
            StatusText = $"用户词库保存失败：{_userDictionary.LastError}";
        }

        if (english && _englishDictionary is not null
            && !_englishDictionary.Save() && _englishDictionary.LastError is not null)
        {
            StatusText = $"英文词库保存失败：{_englishDictionary.LastError}";
        }
    }

    public void RefreshTargetHint()
    {
        var target = _commitService.CurrentTarget;
        TargetHint = target.IsValid
            ? $"目标：{target.DisplayName}"
            : "目标：未记录（将使用剪贴板）";
    }

    private void ClearStrokesInternal()
    {
        Strokes.Clear();
        ClearCandidatePool();
        PageCount = 0;
        PageIndex = 0;
        CancelRecognition();
        _autoRecognizeTimer.Stop();
    }

    private void ScheduleAutoRecognize()
    {
        _autoRecognizeTimer.Stop();

        if (!AutoRecognize || Strokes.Count == 0)
        {
            return;
        }

        _autoRecognizeTimer.Interval = TimeSpan.FromMilliseconds(
            NmCompat.Clamp(_settingsAccessor().AutoRecognizeDelayMs, 40, 5000));
        _autoRecognizeTimer.Start();
    }

    /// <summary>
    /// 作废当前识别。关键：只 Cancel，绝不在这里 Dispose CTS。
    ///
    /// 之前的实现在 Cancel() 后立刻 Dispose()，而 token 已经传给识别任务并在异步
    /// 进行中持有。旧识别完成/取消时访问已释放 CTS 的回调注册可能触发难以捕获的异常。
    ///
    /// CTS 是轻量对象：取消后不再被新识别引用，交给 GC 回收即可；旧任务在它的
    /// finally 里若发现代号已变也不会复位状态。这样既安全又无需复杂的引用计数。
    /// </summary>
    private void CancelRecognition()
    {
        // 作废代号，旧识别的结果即使返回也会被丢弃。
        _recognitionThrottle.Cancel();

        var cts = _recognitionCts;
        if (cts is null)
        {
            IsRecognizing = false;
            return;
        }

        try
        {
            // 只发出取消信号，不 Dispose —— token 仍可能被在途识别任务持有。
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 极端竞态下已被回收，忽略即可。
        }

        // 不再持有引用；旧任务结束后由 GC 回收，避免 disposing 竞态导致的 native 崩溃。
        _recognitionCts = null;

        // 被取消的任务在 finally 里发现代号已变，不会再复位这个标志，这里主动收尾。
        IsRecognizing = false;
    }

    private async void OnAutoRecognizeTick(object? sender, EventArgs e)
    {
        _autoRecognizeTimer.Stop();

        if (!AutoRecognize || IsRecognizing || Strokes.Count == 0 || InputMode != InputMode.Handwriting)
        {
            return;
        }

        var now = NmCompat.TickCount64;
        if (!_recognitionThrottle.ShouldTrigger(_lastInputTimestampMs, now))
        {
            // 还在防抖窗口内：补足剩余时间再触发，连续书写时只识别最后一段。
            var remaining = _recognitionThrottle.DebounceMs - (int)(now - _lastInputTimestampMs);
            if (remaining > 0)
            {
                _autoRecognizeTimer.Interval = TimeSpan.FromMilliseconds(remaining);
                _autoRecognizeTimer.Start();
            }

            return;
        }

        await RecognizeCoreAsync();
    }
}
