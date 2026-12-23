using HandwritingIme.Core.Services;

namespace HandwritingIme.Core.Models;

/// <summary>界面主题。</summary>
public enum ThemeMode
{
    Light = 0,
    Dark = 1,

    /// <summary>自动：根据当前键盘风格生成整套匹配的面板配色。</summary>
    Auto = 2,
}

/// <summary>
/// 悬浮球 / 托盘图标配色：默认（钢笔原图普鲁士蓝 #003153，免费）及
/// 取自轻格分窗 LitheZones 的 11 种主题强调色 + 墨黑
/// （https://gitee.com/learcat/lithezones，share/panel.py ACCENTS）。
/// 枚举成员名保留旧版以保证 settings.json 中的名称继续有效；
/// 新增项在末尾追加数值，不影响已保存设置。
/// </summary>
public enum IconTone
{
    Blue = 0,      // 蔚蓝 #2D7FF9
    Mint = 1,      // 青绿 #00A870
    Violet = 2,    // 紫罗兰 #8E5CF7
    Orange = 3,    // 暖橙 #F5A623
    Crimson = 4,   // 朱红 #E54545
    Cyan = 5,      // 青蓝 #00A0B0
    InkBlue = 6,   // 靛青 #4457C9
    DarkGreen = 7, // 松绿 #2E7D5B
    Pink = 8,      // 玫红 #D81B60
    Gold = 9,      // 琥珀 #B7791F
    Gray = 10,     // 石墨 #5B6573
    InkBlack = 11, // 墨黑：安装图标同款近黑深石墨 + 对角光泽（新增配色）
    Default = 12,  // 默认：普鲁士蓝 #003153（钢笔原图原色，免费）
}

/// <summary>悬浮球外形：圆形 / 圆角方形。托盘图标始终保持圆角方形。</summary>
public enum FloatingBallShape
{
    Round = 0,
    Square = 1,
}

/// <summary>
/// 悬浮球图案：钢笔（默认，白色钢笔笔尖与笔迹）/ 手写笔（原默认白色笔剪影）/
/// 深灰鼠标（圆底近黑）/ 多彩鼠标（圆底鲜明跟随主题色）。
/// 钢笔与手写笔同时驱动悬浮球与托盘；鼠标图案仅影响悬浮球，托盘保持当前钢笔/手写笔图案。
/// 配色统一由 IconTone 控制。
/// </summary>
public enum FloatingBallIcon
{
    Pen = 0,
    Mouse = 1,
    MouseVivid = 2,
    FountainPen = 3,
}

/// <summary>虚拟键盘 / 手写侧栏的键帽造型风格。</summary>
public enum KeyStyle
{
    Classic = 0,   // 经典实体：小圆角 + 描边 + 底部投影
    Ios = 1,       // 苹果圆润：大圆角 + 无描边 + 柔和短投影
    Flat = 2,      // 扁平简洁：中圆角 + 无描边 + 无投影
    Raised = 3,    // 立体凸起：中圆角 + 描边 + 厚投影
    Mechanical = 4,// 机械轴体：硬朗小圆角 + 描边 + 四周露出的深空灰轴座 + 青轴高亮
    VintageTypewriter = 5,// 复古打字机：大圆角近圆键面 + 黄铜粗边 + 米白字符
    DarkGray = 6,      // 深空灰：炭灰底板 + 中灰圆角键帽 + 浅灰字（参考图1）
    ColorfulLight = 7, // 浅色立体彩键：近白键帽 + 青功能键/红退格/黄回车（参考图2）
    SlateFunction = 8, // 深灰功能键立体：白键帽 + 深灰功能键 + 黄回车（参考图3）
    BaiduWhite = 9,    // 百度灰白立体：白键帽灰描边 + 蓝回车（参考图4）
    CreamNine = 10,    // 九宫格米白：米黄底板 + 纯白圆角键帽 + 蓝回车（参考图5）
    LotusPink = 25, // 参考截图还原款
}

/// <summary>上屏方式。</summary>
public enum InjectionMethod
{
    /// <summary>自动：剪贴板优先（Ctrl+V 通吃自绘/标准输入框），SendInput 不再自动首选。</summary>
    Auto = 0,

    /// <summary>强制使用 SendInput 注入 Unicode 字符。</summary>
    SendInput = 1,

    /// <summary>强制使用剪贴板 + Ctrl+V。</summary>
    Clipboard = 2,
}

/// <summary>识别后端类型。</summary>
public enum RecognizerKind
{
    /// <summary>系统 Tablet PC 识别器（Microsoft.Ink），Win7 起自带，需安装中文手写识别器。</summary>
    WindowsInk = 0,

    /// <summary>ONNX 单字模型（占位实现，尚未接入）。</summary>
    Onnx = 1,

    /// <summary>PaddleOCR（外置本地服务，rec-only 手写识别）。</summary>
    PaddleOcr = 2,

    /// <summary>双引擎：优先 Windows Ink，失败 / 无候选回退 PaddleOCR。</summary>
    Dual = 3,
}

/// <summary>候选翻页键。</summary>
public enum PageKeys
{
    /// <summary>逗号 / 句号（有编码时翻页，空编码时上屏全角标点）。</summary>
    CommaPeriod = 0,

    /// <summary>左右方向键。</summary>
    ArrowLeftRight = 1,
}

/// <summary>
/// 应用设置。纯 POCO，可直接 JSON 序列化；<see cref="Normalize"/> 负责把越界值夹回合法区间。
/// </summary>
public sealed class AppSettings
{
    public const string DefaultHotkey = "Ctrl+Alt+H";
    public const string DefaultModeHotkey = "Ctrl+Alt+M";

    /// <summary>全局热键文本，例如 "Ctrl+Alt+H"。</summary>
    public string Hotkey { get; set; } = DefaultHotkey;

    /// <summary>循环切换输入模式的全局热键。</summary>
    public string ModeSwitchHotkey { get; set; } = DefaultModeHotkey;

    /// <summary>默认输入模式（手写 / 拼音 / 笔画 / 英文符号）。</summary>
    public InputMode DefaultInputMode { get; set; } = InputMode.Handwriting;

    /// <summary>模糊音设置，默认全部关闭。</summary>
    public FuzzyPinyinOptions FuzzyPinyin { get; set; } = new();

    /// <summary>候选翻页键。</summary>
    public PageKeys PageKeys { get; set; } = PageKeys.CommaPeriod;

    /// <summary>候选字数量（1..20）。</summary>
    public int CandidateCount { get; set; } = 6;

    /// <summary>英文模式：输入前缀时显示单词补全。</summary>
    public bool EnglishCompletion { get; set; } = true;

    /// <summary>中文模式：上屏一个字后给出以它开头的联想词组（默认开启）。</summary>
    public bool ChineseAssociation { get; set; } = true;

    /// <summary>英文模式：候选条显示的建议条数（1..20）。</summary>
    public int EnglishSuggestionCount { get; set; } = 8;

    /// <summary>英文模式：没有补全时给出编辑距离 1 的拼写建议。</summary>
    public bool EnglishAutoCorrect { get; set; } = true;

    /// <summary>英文模式：句首自动大写。</summary>
    public bool EnglishSentenceCapitalization { get; set; } = true;

    /// <summary>手写板宽度（DIP）。全新安装默认 540（旧版 560）。</summary>
    public double PadWidth { get; set; } = 540;

    /// <summary>手写板高度（DIP）。全新安装默认 360（旧版随 DefaultPanelHeight=380）。</summary>
    public double PadHeight { get; set; } = 360;

    public ThemeMode Theme { get; set; } = ThemeMode.Auto;

    /// <summary>悬浮球 / 托盘图标配色（同步切换）：默认普鲁士蓝。</summary>
    public IconTone IconTone { get; set; } = IconTone.Default;

    /// <summary>键帽造型风格（虚拟键盘与手写侧栏同步）。</summary>
    public KeyStyle KeyStyle { get; set; } = KeyStyle.Classic;

    public InjectionMethod InjectionMethod { get; set; } = InjectionMethod.Auto;

    /// <summary>默认书写模式。</summary>
    public WritingMode WritingMode { get; set; } = WritingMode.SingleCharacter;

    /// <summary>停笔后自动识别。</summary>
    public bool AutoRecognize { get; set; } = true;

    /// <summary>停笔后等待多久自动识别（毫秒）。默认 80，做到每完成一笔就即时识别。</summary>
    public int AutoRecognizeDelayMs { get; set; } = 80;

    /// <summary>识别后端。默认双引擎（优先 Windows Ink，回退 PaddleOCR）。</summary>
    public RecognizerKind Recognizer { get; set; } = RecognizerKind.Dual;

    /// <summary>本地 PaddleOCR HTTP 服务地址（模型外置在服务里）。</summary>
    public string PaddleOcrEndpoint { get; set; } = "http://127.0.0.1:8868/ocr";

    /// <summary>语音识别后端。</summary>
    public SpeechBackendKind SpeechBackend { get; set; } = SpeechBackendKind.SystemSpeech;

    /// <summary>最长录音时长（秒），10~300，默认 60。</summary>
    public int SpeechMaxDurationSeconds { get; set; } = 60;

    /// <summary>语音结束后直接上屏，还是先进入候选条 / 评审框。</summary>
    public SpeechResultMode SpeechResultMode { get; set; } = SpeechResultMode.DirectCommit;

    /// <summary>Whisper 模型文件路径（模型不入库，由用户下载后指定）。</summary>
    public string WhisperModelPath { get; set; } = string.Empty;

    /// <summary>启动时是否立即显示手写板。</summary>
    public bool ShowPadOnStartup { get; set; }

    // ---------- 虚拟键盘 ----------

    /// <summary>拼音模式是否展开虚拟键盘（记住上次状态）。</summary>
    public bool KeyboardExpandedInPinyin { get; set; } = true;

    /// <summary>笔画模式是否展开虚拟键盘（记住上次状态）。</summary>
    public bool KeyboardExpandedInStroke { get; set; } = true;

    /// <summary>英文模式是否展开虚拟键盘（记住上次状态）。</summary>
    public bool KeyboardExpandedInEnglish { get; set; } = true;

    /// <summary>虚拟键盘按键大小档位（命中区不小于 40 DIP）。</summary>
    public KeyboardKeySize KeyboardKeySize { get; set; } = KeyboardKeySize.Medium;

    /// <summary>拼音模式使用的键盘布局：26 键全拼或 9 键 T9（记住上次选择）。</summary>
    public PinyinKeyboardLayoutMode PinyinKeyboardLayout { get; set; } = PinyinKeyboardLayoutMode.Qwerty26;

    /// <summary>键盘挂钩模式：默认只在必要时拦截，可完全关闭。</summary>
    public KeyboardHookMode HookMode { get; set; } = KeyboardHookMode.Minimal;

    // ---------- 悬浮球 ----------

    /// <summary>锁定悬浮球位置（禁止拖动）。</summary>
    public bool LockFloatingBall { get; set; }

    /// <summary>悬浮球不透明度（0.00~1.00）。默认 1.00 对应界面「透明度 0%」（完全不透明），
    /// 避免 Win7 下半透明分层窗口出现棋盘格/分块显示异常。</summary>
    public double FloatingBallOpacity { get; set; } = 1.0;

    /// <summary>悬浮球缩放（0.7~1.5）。默认 0.80 对应界面「缩放 0.80×」。</summary>
    public double FloatingBallScale { get; set; } = 0.8;

    /// <summary>悬浮球外形：圆形（默认）/ 圆角方形。</summary>
    public FloatingBallShape FloatingBallShape { get; set; } = FloatingBallShape.Round;

    /// <summary>悬浮球与托盘图案：钢笔（默认）/ 手写笔（原默认）/ 鼠标（仅悬浮球）。</summary>
    public FloatingBallIcon FloatingBallIcon { get; set; } = FloatingBallIcon.FountainPen;

    /// <summary>是否显示系统托盘图标；关闭后仍可用热键 / 悬浮球。</summary>
    public bool ShowTrayIcon { get; set; } = true;

    // ---------- 自动弹出 ----------

    /// <summary>点击可输入区域时自动弹出手写板（首次安装默认关闭，可手动开启）。</summary>
    public bool AutoPopupOnEditText { get; set; }

    /// <summary>开机启动：登录后自动运行本程序（默认开启）。</summary>
    public bool AutoStart { get; set; } = true;

    /// <summary>鼠标左键点击输入框作为触发源。</summary>
    public bool AutoPopupOnMouseClick { get; set; } = true;

    /// <summary>触屏 / 触控笔点击输入框作为触发源。</summary>
    public bool AutoPopupOnTouchClick { get; set; } = true;

    /// <summary>检测到可编辑光标时作为触发源。</summary>
    public bool AutoPopupOnCaret { get; set; } = true;

    /// <summary>检测到输入焦点进入可编辑控件时作为触发源。</summary>
    public bool AutoPopupOnFocus { get; set; } = true;

    /// <summary>焦点离开文本框时自动收起手写板。</summary>
    public bool HideOnFocusLeave { get; set; }

    /// <summary>闲置一段时间后自动隐藏悬浮球，检测到输入意图时自动恢复（托盘菜单开关）。</summary>
    public bool IdleHideFloatingBall { get; set; }

    /// <summary>点击输入框自动弹出时，把手写板定位到点击位置附近（默认开启，与多文一致）。</summary>
    public bool ShowPadAtClickPosition { get; set; } = true;

    // ---------- 工具栏 ----------

    /// <summary>显示顶部模式切换栏（拼音 / 手写 / 笔画 / 数字）。</summary>
    public bool ShowModeBar { get; set; } = true;

    /// <summary>悬浮球上次的左上角 X（DIP）；null 表示尚未记录。</summary>
    public double? FloatingBallLeft { get; set; }

    /// <summary>悬浮球上次的左上角 Y（DIP）；null 表示尚未记录。</summary>
    public double? FloatingBallTop { get; set; }

    /// <summary>悬浮球吸附的边缘（仅用于展示与调试，恢复位置时按实际坐标重新计算）。</summary>
    public BallDockEdge FloatingBallEdge { get; set; } = BallDockEdge.None;

    /// <summary>悬浮球左上角的物理像素 X（跨显示器 / 高 DPI 恢复时优先使用）。</summary>
    public double? FloatingBallPhysicalX { get; set; }

    /// <summary>悬浮球左上角的物理像素 Y。</summary>
    public double? FloatingBallPhysicalY { get; set; }

    // ---------- 诊断 ----------

    /// <summary>把识别耗时写入 error.log（排查“出候选慢”时开启）。</summary>
    public bool LogRecognitionTiming { get; set; }

    /// <summary>返回一份夹取到合法区间的副本，不修改自身。</summary>
    public AppSettings Normalize()
    {
        var hotkey = string.IsNullOrWhiteSpace(Hotkey) ? DefaultHotkey : Hotkey.Trim();
        if (!HotkeyParser.TryParse(hotkey, out var gesture) || gesture is null || !gesture.HasModifier)
        {
            hotkey = DefaultHotkey;
        }

        var modeHotkey = string.IsNullOrWhiteSpace(ModeSwitchHotkey) ? DefaultModeHotkey : ModeSwitchHotkey.Trim();
        if (!HotkeyParser.TryParse(modeHotkey, out var modeGesture) || modeGesture is null || !modeGesture.HasModifier)
        {
            modeHotkey = DefaultModeHotkey;
        }

        var theme = NmCompat.IsDefined(Theme) ? Theme : ThemeMode.Auto;
        var iconTone = NmCompat.IsDefined(IconTone) ? IconTone : IconTone.Default;
        var keyStyle = NmCompat.IsDefined(KeyStyle) ? KeyStyle : KeyStyle.Classic;
        var injection = NmCompat.IsDefined(InjectionMethod) ? InjectionMethod : HandwritingIme.Core.Models.InjectionMethod.Auto;
        var writingMode = NmCompat.IsDefined(WritingMode) ? WritingMode : HandwritingIme.Core.Models.WritingMode.SingleCharacter;
        var recognizer = NmCompat.IsDefined(Recognizer) ? Recognizer : RecognizerKind.WindowsInk;
        var inputMode = NmCompat.IsDefined(DefaultInputMode) ? DefaultInputMode : InputMode.Handwriting;
        var pageKeys = NmCompat.IsDefined(PageKeys) ? PageKeys : HandwritingIme.Core.Models.PageKeys.CommaPeriod;
        var speechBackend = NmCompat.IsDefined(SpeechBackend) ? SpeechBackend : SpeechBackendKind.SystemSpeech;
        var speechResultMode = Enum.IsDefined(typeof(HandwritingIme.Core.Models.SpeechResultMode), SpeechResultMode)
            ? SpeechResultMode
            : HandwritingIme.Core.Models.SpeechResultMode.DirectCommit;
        var keySize = NmCompat.IsDefined(KeyboardKeySize) ? KeyboardKeySize : KeyboardKeySize.Medium;
        var pinyinKeyboard = NmCompat.IsDefined(PinyinKeyboardLayout) ? PinyinKeyboardLayout : PinyinKeyboardLayoutMode.Qwerty26;
        var hookMode = NmCompat.IsDefined(HookMode) ? HookMode : Services.KeyboardHookMode.Minimal;
        var ballEdge = NmCompat.IsDefined(FloatingBallEdge) ? FloatingBallEdge : BallDockEdge.None;
        var ballShape = NmCompat.IsDefined(FloatingBallShape) ? FloatingBallShape : FloatingBallShape.Round;
        var ballIcon = NmCompat.IsDefined(FloatingBallIcon) ? FloatingBallIcon : FloatingBallIcon.FountainPen;

        return new AppSettings
        {
            Hotkey = hotkey,
            ModeSwitchHotkey = modeHotkey,
            DefaultInputMode = inputMode,
            FuzzyPinyin = FuzzyPinyin?.Copy() ?? new FuzzyPinyinOptions(),
            PageKeys = pageKeys,
            CandidateCount = NmCompat.Clamp(CandidateCount, 1, 20),
            EnglishCompletion = EnglishCompletion,
            ChineseAssociation = ChineseAssociation,
            EnglishSuggestionCount = NmCompat.Clamp(EnglishSuggestionCount, 1, 20),
            EnglishAutoCorrect = EnglishAutoCorrect,
            EnglishSentenceCapitalization = EnglishSentenceCapitalization,
            PadWidth = NmCompat.Clamp(PadWidth, VirtualKeyboardLayouts.MinimumPanelWidth, VirtualKeyboardLayouts.MaximumPanelWidth),
            PadHeight = NmCompat.Clamp(PadHeight, VirtualKeyboardLayouts.MinimumPanelHeight, VirtualKeyboardLayouts.MaximumPanelHeight),
            Theme = theme,
            IconTone = iconTone,
            KeyStyle = keyStyle,
            InjectionMethod = injection,
            WritingMode = writingMode,
            AutoRecognize = AutoRecognize,
            AutoRecognizeDelayMs = NmCompat.Clamp(AutoRecognizeDelayMs, 40, 5000),
            Recognizer = recognizer,
            SpeechBackend = speechBackend,
            SpeechMaxDurationSeconds = NmCompat.Clamp(
                SpeechMaxDurationSeconds,
                Services.SpeechBackendSelector.MinDurationSeconds,
                Services.SpeechBackendSelector.MaxDurationSeconds),
            SpeechResultMode = speechResultMode,
            WhisperModelPath = WhisperModelPath?.Trim() ?? string.Empty,
            ShowPadOnStartup = ShowPadOnStartup,
            KeyboardExpandedInPinyin = KeyboardExpandedInPinyin,
            KeyboardExpandedInStroke = KeyboardExpandedInStroke,
            KeyboardExpandedInEnglish = KeyboardExpandedInEnglish,
            KeyboardKeySize = keySize,
            PinyinKeyboardLayout = pinyinKeyboard,
            HookMode = hookMode,
            LockFloatingBall = LockFloatingBall,
            FloatingBallOpacity = NmCompat.Clamp(
                double.IsNaN(FloatingBallOpacity) ? 1.0 : FloatingBallOpacity, 0.0, 1.0),
            FloatingBallScale = NmCompat.Clamp(
                double.IsNaN(FloatingBallScale) ? 1.0 : FloatingBallScale, 0.7, 1.5),
            FloatingBallShape = ballShape,
            FloatingBallIcon = ballIcon,
            ShowTrayIcon = ShowTrayIcon,
            AutoPopupOnEditText = AutoPopupOnEditText,
            AutoStart = AutoStart,
            AutoPopupOnMouseClick = AutoPopupOnMouseClick,
            AutoPopupOnTouchClick = AutoPopupOnTouchClick,
            AutoPopupOnCaret = AutoPopupOnCaret,
            AutoPopupOnFocus = AutoPopupOnFocus,
            HideOnFocusLeave = HideOnFocusLeave,
            IdleHideFloatingBall = IdleHideFloatingBall,
            ShowPadAtClickPosition = ShowPadAtClickPosition,
            ShowModeBar = ShowModeBar,
            FloatingBallLeft = ClampBallCoordinate(FloatingBallLeft),
            FloatingBallTop = ClampBallCoordinate(FloatingBallTop),
            FloatingBallEdge = ballEdge,
            FloatingBallPhysicalX = ClampBallCoordinate(FloatingBallPhysicalX),
            FloatingBallPhysicalY = ClampBallCoordinate(FloatingBallPhysicalY),
            LogRecognitionTiming = LogRecognitionTiming,
        };
    }

    /// <summary>
    /// 兼容旧调用：完全未授权时把两类授权配置都夹回免费档；
    /// 等价于 <see cref="RestrictForLicense(bool, bool)"/>(isActivated, isActivated)。
    /// </summary>
    public void RestrictForLicense(bool isActivated)
        => RestrictForLicense(isActivated, isActivated);

    /// <summary>
    /// 按能力分别夹取授权配置，对应三档授权：
    /// <list type="bullet">
    /// <item>视觉类（键盘风格 / 图标配色 / 悬浮图案）：年费版、标准版、旗舰版均解锁；仅未授权时夹回免费档。</item>
    /// <item>第三方后端（识别后端 / 语音后端 / Whisper 模型）：仅旗舰版解锁；年费版与标准版均夹回系统自带档。</item>
    /// </list>
    /// </summary>
    /// <param name="isActivated">是否存在任意有效授权（决定视觉类）。</param>
    /// <param name="canUseThirdPartyBackends">是否为旗舰版（决定第三方后端）。</param>
    public void RestrictForLicense(bool isActivated, bool canUseThirdPartyBackends)
    {
        if (!isActivated)
        {
            KeyStyle = KeyStyle.Classic;
            IconTone = IconTone.Default;
            FloatingBallIcon = FloatingBallIcon.FountainPen;
        }

        if (!canUseThirdPartyBackends)
        {
            Recognizer = RecognizerKind.WindowsInk;
            SpeechBackend = SpeechBackendKind.SystemSpeech;
            WhisperModelPath = string.Empty;
        }
    }

    /// <summary>悬浮球坐标允许负值（副屏），但夹取到合理范围，避免损坏的 JSON 让窗口跑到极远处。</summary>
    private static double? ClampBallCoordinate(double? value)
    {
        if (value is null || double.IsNaN(value.Value) || double.IsInfinity(value.Value))
        {
            return null;
        }

        return NmCompat.Clamp(value.Value, -32000, 32000);
    }

    public AppSettings Clone()
    {
        var clone = (AppSettings)MemberwiseClone();
        clone.FuzzyPinyin = FuzzyPinyin?.Copy() ?? new FuzzyPinyinOptions();
        return clone;
    }

}
