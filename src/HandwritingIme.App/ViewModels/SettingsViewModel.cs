using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HandwritingIme.App.Services;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Microsoft.Win32;

namespace HandwritingIme.App.ViewModels;

/// <summary>
/// 下拉框选项（值 + 中文标签）。
/// 设置窗口用自定义 ComboBox 模板，部分情况下会把选项直接 ToString()，
/// 若不重写就会显示成 "Choice { Value = ..., Label = ... }"，故这里返回中文标签。
/// </summary>
public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>设置窗口 ViewModel。保存时校验热键并回传新的设置对象。</summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _original;
    private readonly UserPinyinDictionary? _userDictionary;
    private readonly UserEnglishDictionary? _englishDictionary;
    private readonly ILicenseService? _licenseService;

    public SettingsViewModel(
        AppSettings settings,
        UserPinyinDictionary? userDictionary = null,
        UserEnglishDictionary? englishDictionary = null,
        ILicenseService? licenseService = null)
    {
        // 深拷贝基线：非模态预览期间 App 会原地更新其实例，克隆可避免污染取消回滚的基准。
        _original = settings.Clone();
        _userDictionary = userDictionary;
        _englishDictionary = englishDictionary;
        _licenseService = licenseService;

        _machineDisplay = licenseService?.MachineDisplay ?? "机器码获取失败";
        _isActivated = licenseService?.IsActivated ?? false;
        // 第三方手写/语音后端仅旗舰版可用；年费版、标准版均为 false。
        _canUseThirdPartyBackends = licenseService?.CanUseThirdPartyBackends ?? false;
        _licenseStatusMessage = licenseService?.StatusMessage ?? "未激活";
        // 已授权用户不需要再次确认协议：进入设置即视为已同意。
        _licenseAgreementAccepted = licenseService?.IsActivated ?? false;
        // 授权码长期回填，方便客户保存后重装激活（下次打开设置仍可见）。
        _licenseCodeInput = licenseService?.ActivatedCode ?? string.Empty;

        _hotkeyText = settings.Hotkey;
        _modeHotkeyText = settings.ModeSwitchHotkey;
        _candidateCount = settings.CandidateCount;
        _englishCompletion = settings.EnglishCompletion;
        _chineseAssociation = settings.ChineseAssociation;
        _englishSuggestionCount = settings.EnglishSuggestionCount;
        _englishAutoCorrect = settings.EnglishAutoCorrect;
        _englishSentenceCapitalization = settings.EnglishSentenceCapitalization;
        _padWidth = settings.PadWidth;
        _padHeight = settings.PadHeight;
        _theme = settings.Theme;
        _iconTone = settings.IconTone;
        _keyStyle = settings.KeyStyle;
        _injection = settings.InjectionMethod;
        _autoRecognize = settings.AutoRecognize;
        _mode = settings.WritingMode;
        _recognizer = settings.Recognizer;
        _paddleOcrEndpoint = settings.PaddleOcrEndpoint;
        _speechBackend = settings.SpeechBackend;
        _speechMaxDurationSeconds = settings.SpeechMaxDurationSeconds;
        _speechResultMode = settings.SpeechResultMode;
        _whisperModelPath = settings.WhisperModelPath;
        _defaultInputMode = settings.DefaultInputMode;
        _pageKeyMode = settings.PageKeys;
        _fuzzyZhZ = settings.FuzzyPinyin.ZhZ;
        _fuzzyChC = settings.FuzzyPinyin.ChC;
        _fuzzyShS = settings.FuzzyPinyin.ShS;
        _fuzzyNL = settings.FuzzyPinyin.NL;
        _fuzzyAnAng = settings.FuzzyPinyin.AnAng;
        _fuzzyEnEng = settings.FuzzyPinyin.EnEng;
        _fuzzyInIng = settings.FuzzyPinyin.InIng;
        _keyboardExpandedInPinyin = settings.KeyboardExpandedInPinyin;
        _keyboardExpandedInStroke = settings.KeyboardExpandedInStroke;
        _keyboardExpandedInEnglish = settings.KeyboardExpandedInEnglish;
        _pinyinKeyboardLayout = settings.PinyinKeyboardLayout;
        _hookMode = settings.HookMode;
        _lockFloatingBall = settings.LockFloatingBall;
        _floatingBallOpacity = settings.FloatingBallOpacity;
        _floatingBallScale = settings.FloatingBallScale;
        _floatingBallShape = settings.FloatingBallShape;
        _showTrayIcon = settings.ShowTrayIcon;
        _autoStart = settings.AutoStart;
        _autoPopupOnEditText = settings.AutoPopupOnEditText;
        _autoPopupOnMouseClick = settings.AutoPopupOnMouseClick;
        _autoPopupOnTouchClick = settings.AutoPopupOnTouchClick;
        _autoPopupOnCaret = settings.AutoPopupOnCaret;
        _autoPopupOnFocus = settings.AutoPopupOnFocus;
        _hideOnFocusLeave = settings.HideOnFocusLeave;
        _showModeBar = settings.ShowModeBar;
        _logRecognitionTiming = settings.LogRecognitionTiming;

        // 实时预览：视觉相关属性变化时把当前编辑值打包回传，供写字板即时呈现。
        // 只监听外观类字段，避免热键 / 识别器等输入中逐字变化触发重活。
        PropertyChanged += OnVisualPropertyChanged;
    }

    public event EventHandler<AppSettings>? Saved;

    public event EventHandler? Cancelled;

    /// <summary>视觉设置变化请求实时预览（非模态设置窗口打开期间）。</summary>
    public event EventHandler<AppSettings>? PreviewRequested;

    /// <summary>选择键盘风格 / 图标配色时请求打开手写板并切到 26 键预览键帽。</summary>
    public event EventHandler? KeyboardStylePreviewRequested;

    private static readonly HashSet<string> VisualPropertyNames = new(StringComparer.Ordinal)
    {
        nameof(Theme), nameof(IconTone), nameof(KeyStyle),
        nameof(PadWidth), nameof(PadHeight),
        nameof(PinyinKeyboardLayout),
        nameof(ShowModeBar), nameof(CandidateCount),
        nameof(LockFloatingBall),
        nameof(FloatingBallOpacity), nameof(FloatingBallScale), nameof(FloatingBallShape), nameof(ShowTrayIcon),
    };

    private void OnVisualPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not null && VisualPropertyNames.Contains(e.PropertyName))
        {
            PreviewRequested?.Invoke(this, BuildSettings());
        }

        // 键盘风格 / 图标配色变化：请求把手写板切到 26 键展示键帽效果。
        if (e.PropertyName is nameof(KeyStyle) or nameof(IconTone))
        {
            KeyboardStylePreviewRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    public IReadOnlyList<int> CandidateCountOptions { get; } = new[] { 4, 6, 8, 10, 12, 16, 20 };

    public IReadOnlyList<Choice<ThemeMode>> ThemeOptions { get; } = new[]
    {
        new Choice<ThemeMode>(ThemeMode.Light, "浅色"),
        new Choice<ThemeMode>(ThemeMode.Dark, "深色"),
        new Choice<ThemeMode>(ThemeMode.Auto, "自动"),
    };

    public IReadOnlyList<Choice<IconTone>> IconToneOptions { get; } = new[]
    {
        new Choice<IconTone>(IconTone.Default, "默认"),
        new Choice<IconTone>(IconTone.Blue, "蔚蓝"),
        new Choice<IconTone>(IconTone.Mint, "青绿"),
        new Choice<IconTone>(IconTone.Violet, "紫罗兰"),
        new Choice<IconTone>(IconTone.Orange, "暖橙"),
        new Choice<IconTone>(IconTone.Crimson, "朱红"),
        new Choice<IconTone>(IconTone.Cyan, "青蓝"),
        new Choice<IconTone>(IconTone.InkBlue, "靛青"),
        new Choice<IconTone>(IconTone.DarkGreen, "松绿"),
        new Choice<IconTone>(IconTone.Pink, "玫红"),
        new Choice<IconTone>(IconTone.Gold, "琥珀"),
        new Choice<IconTone>(IconTone.Gray, "石墨"),
    };

    public IReadOnlyList<Choice<KeyStyle>> KeyStyleOptions { get; } = new[]
    {
        new Choice<KeyStyle>(KeyStyle.Classic, "轻格经典"),
        new Choice<KeyStyle>(KeyStyle.Ios, "苹果圆润"),
        new Choice<KeyStyle>(KeyStyle.Flat, "扁平简洁"),
        new Choice<KeyStyle>(KeyStyle.Raised, "立体凸起"),
        new Choice<KeyStyle>(KeyStyle.Mechanical, "机械轴体"),
        new Choice<KeyStyle>(KeyStyle.VintageTypewriter, "复古打字机"),
        new Choice<KeyStyle>(KeyStyle.DarkGray, "深空灰"),
        new Choice<KeyStyle>(KeyStyle.ColorfulLight, "浅色彩键"),
        new Choice<KeyStyle>(KeyStyle.SlateFunction, "深灰功能键"),
        new Choice<KeyStyle>(KeyStyle.BaiduWhite, "百度灰白"),
        new Choice<KeyStyle>(KeyStyle.CreamNine, "九宫格米白"),
        new Choice<KeyStyle>(KeyStyle.LotusPink, "藕粉柔"),
    };

    public IReadOnlyList<Choice<InjectionMethod>> InjectionOptions { get; } = new[]
    {
        new Choice<InjectionMethod>(InjectionMethod.Auto, "自动（剪贴板优先）"),
        new Choice<InjectionMethod>(InjectionMethod.SendInput, "仅 SendInput（不推荐）"),
        new Choice<InjectionMethod>(InjectionMethod.Clipboard, "仅剪贴板 + Ctrl+V"),
    };

    public IReadOnlyList<Choice<WritingMode>> WritingModeOptions { get; } = new[]
    {
        new Choice<WritingMode>(WritingMode.SingleCharacter, "单字"),
        new Choice<WritingMode>(WritingMode.Continuous, "连续书写"),
    };

    private static readonly IReadOnlyList<Choice<RecognizerKind>> AllRecognizerOptions = new[]
    {
        new Choice<RecognizerKind>(RecognizerKind.Dual, "双引擎（优先 Windows Ink，回退 PaddleOCR）"),
        new Choice<RecognizerKind>(RecognizerKind.WindowsInk, "Windows Ink（系统自带）"),
        new Choice<RecognizerKind>(RecognizerKind.PaddleOcr, "PaddleOCR（本地服务）"),
        new Choice<RecognizerKind>(RecognizerKind.Onnx, "ONNX 单字模型（占位，未接入）"),
    };

    private static readonly IReadOnlyList<Choice<RecognizerKind>> FreeRecognizerOptions = new[]
    {
        new Choice<RecognizerKind>(RecognizerKind.WindowsInk, "Windows Ink（系统自带）"),
    };

    /// <summary>未激活或年费版/标准版只开放 Windows Ink；仅旗舰版开放全部识别后端。</summary>
    public IReadOnlyList<Choice<RecognizerKind>> RecognizerOptions
        => CanUseThirdPartyBackends ? AllRecognizerOptions : FreeRecognizerOptions;

    private static readonly IReadOnlyList<Choice<SpeechBackendKind>> AllSpeechBackendOptions =
        SpeechBackendCatalog.All
            .Select(info => new Choice<SpeechBackendKind>(info.Kind, info.Label))
            .ToArray();

    private static readonly IReadOnlyList<Choice<SpeechBackendKind>> FreeSpeechBackendOptions = new[]
    {
        new Choice<SpeechBackendKind>(SpeechBackendKind.SystemSpeech, "Windows 语音识别（SAPI）"),
    };

    /// <summary>未激活或年费版/标准版只开放系统语音；Whisper 本地模型仅旗舰版可用。</summary>
    public IReadOnlyList<Choice<SpeechBackendKind>> SpeechBackendOptions
        => CanUseThirdPartyBackends ? AllSpeechBackendOptions : FreeSpeechBackendOptions;

    public IReadOnlyList<int> SpeechDurationOptions { get; } = new[] { 15, 30, 60, 90, 120, 180, 300 };

    public IReadOnlyList<Choice<SpeechResultMode>> SpeechResultModeOptions { get; } = new[]
    {
        new Choice<SpeechResultMode>(SpeechResultMode.DirectCommit, "识别结束后直接上屏"),
        new Choice<SpeechResultMode>(SpeechResultMode.Candidate, "先进候选条 / 评审框"),
    };

    public IReadOnlyList<Choice<InputMode>> InputModeOptions { get; } = new[]
    {
        new Choice<InputMode>(InputMode.Handwriting, "手写"),
        new Choice<InputMode>(InputMode.Pinyin, "拼音"),
        new Choice<InputMode>(InputMode.Stroke, "笔画"),
        new Choice<InputMode>(InputMode.EnglishSymbol, "英文 / 符号"),
    };

    public IReadOnlyList<Choice<PageKeys>> PageKeyOptions { get; } = new[]
    {
        new Choice<PageKeys>(PageKeys.CommaPeriod, "逗号 / 句号（有编码时翻页）"),
        new Choice<PageKeys>(PageKeys.ArrowLeftRight, "左右方向键"),
    };

    public IReadOnlyList<Choice<PinyinKeyboardLayoutMode>> PinyinKeyboardLayoutOptions { get; } = new[]
    {
        new Choice<PinyinKeyboardLayoutMode>(PinyinKeyboardLayoutMode.Qwerty26, "26 键全拼（QWERTY）"),
        new Choice<PinyinKeyboardLayoutMode>(PinyinKeyboardLayoutMode.T9Nine, "9 键拼音（T9）"),
    };

    public IReadOnlyList<Choice<KeyboardHookMode>> HookModeOptions { get; } = new[]
    {
        new Choice<KeyboardHookMode>(KeyboardHookMode.Minimal, "按需拦截（默认，绝不吞字母）"),
        new Choice<KeyboardHookMode>(KeyboardHookMode.CaptureLetters, "同时接管字母（物理键盘打拼音）"),
        new Choice<KeyboardHookMode>(KeyboardHookMode.Off, "完全关闭键盘钩子"),
    };

    [ObservableProperty]
    private string _hotkeyText;

    [ObservableProperty]
    private string _modeHotkeyText;

    [ObservableProperty]
    private int _candidateCount;

    [ObservableProperty]
    private bool _englishCompletion;

    [ObservableProperty]
    private bool _chineseAssociation;

    [ObservableProperty]
    private int _englishSuggestionCount;

    [ObservableProperty]
    private bool _englishAutoCorrect;

    [ObservableProperty]
    private bool _englishSentenceCapitalization;

    [ObservableProperty]
    private double _padWidth;

    [ObservableProperty]
    private double _padHeight;

    [ObservableProperty]
    private ThemeMode _theme;

    [ObservableProperty]
    private IconTone _iconTone;

    [ObservableProperty]
    private KeyStyle _keyStyle;

    [ObservableProperty]
    private InjectionMethod _injection;

    [ObservableProperty]
    private bool _autoRecognize;

    [ObservableProperty]
    private WritingMode _mode;

    [ObservableProperty]
    private RecognizerKind _recognizer;

    [ObservableProperty]
    private string _paddleOcrEndpoint = string.Empty;

    [ObservableProperty]
    private SpeechBackendKind _speechBackend;

    [ObservableProperty]
    private int _speechMaxDurationSeconds;

    [ObservableProperty]
    private SpeechResultMode _speechResultMode;

    [ObservableProperty]
    private string _whisperModelPath = string.Empty;

    [ObservableProperty]
    private InputMode _defaultInputMode;

    [ObservableProperty]
    private PageKeys _pageKeyMode;

    [ObservableProperty]
    private bool _fuzzyZhZ;

    [ObservableProperty]
    private bool _fuzzyChC;

    [ObservableProperty]
    private bool _fuzzyShS;

    [ObservableProperty]
    private bool _fuzzyNL;

    [ObservableProperty]
    private bool _fuzzyAnAng;

    [ObservableProperty]
    private bool _fuzzyEnEng;

    [ObservableProperty]
    private bool _fuzzyInIng;

    [ObservableProperty]
    private bool _keyboardExpandedInPinyin;

    [ObservableProperty]
    private bool _keyboardExpandedInStroke;

    [ObservableProperty]
    private bool _keyboardExpandedInEnglish;

    [ObservableProperty]
    private PinyinKeyboardLayoutMode _pinyinKeyboardLayout;

    [ObservableProperty]
    private KeyboardHookMode _hookMode;

    [ObservableProperty]
    private bool _lockFloatingBall;

    [ObservableProperty]
    private double _floatingBallOpacity;

    /// <summary>
    /// 设置界面展示的「透明度」：0% = 完全不透明，80% = 最透明。
    /// 内部 <see cref="FloatingBallOpacity"/> 保存的是不透明度，两者互为补数。
    /// </summary>
    /// <summary>Win7 分层窗口半透明会出现棋盘格 / 分块伪影，仅 Win8+ 开放透明度滑块。</summary>
    public bool IsTransparencySupported =>
        !(Environment.OSVersion.Version.Major == 6 && Environment.OSVersion.Version.Minor == 1);

    public string TransparencyHint => IsTransparencySupported
        ? "0% 为完全不透明，向右越透明"
        : "Win7 系统不支持悬浮球半透明，已固定为完全不透明";

    public double FloatingBallTransparency
    {
        get => IsTransparencySupported ? Math.Round((1d - FloatingBallOpacity) * 100d, 0) : 0d;
        set
        {
            var clamped = NmCompat.Clamp(value, 0d, 80d);
            var opacity = Math.Round(1d - clamped / 100d, 2);
            if (Math.Abs(FloatingBallOpacity - opacity) > 0.0001)
            {
                FloatingBallOpacity = opacity;
            }
            OnPropertyChanged();
        }
    }

    partial void OnFloatingBallOpacityChanged(double value)
    {
        OnPropertyChanged(nameof(FloatingBallTransparency));
    }

    [ObservableProperty]
    private double _floatingBallScale;

    [ObservableProperty]
    private FloatingBallShape _floatingBallShape;

    public IReadOnlyList<Choice<FloatingBallShape>> FloatingBallShapeOptions { get; } = new[]
    {
        new Choice<FloatingBallShape>(FloatingBallShape.Round, "圆形"),
        new Choice<FloatingBallShape>(FloatingBallShape.Square, "圆角方形"),
    };

    [ObservableProperty]
    private bool _showTrayIcon;

    [ObservableProperty]
    private bool _autoStart;

    [ObservableProperty]
    private bool _autoPopupOnEditText;

    [ObservableProperty]
    private bool _autoPopupOnMouseClick;

    [ObservableProperty]
    private bool _autoPopupOnTouchClick;

    [ObservableProperty]
    private bool _autoPopupOnCaret;

    [ObservableProperty]
    private bool _autoPopupOnFocus;

    [ObservableProperty]
    private bool _hideOnFocusLeave;

    [ObservableProperty]
    private bool _showModeBar;

    [ObservableProperty]
    private bool _logRecognitionTiming;

    [ObservableProperty]
    private string? _errorMessage;

    // ---- 授权（无试用期；未激活仅显示水印） ----

    [ObservableProperty]
    private string _machineDisplay;

    [ObservableProperty]
    private bool _isActivated;

    /// <summary>是否可接入第三方手写/语音后端：仅旗舰版为 true。年费版、标准版为 false。</summary>
    [ObservableProperty]
    private bool _canUseThirdPartyBackends;

    [ObservableProperty]
    private string _licenseStatusMessage;

    [ObservableProperty]
    private string _licenseCodeInput = string.Empty;

    [ObservableProperty]
    private bool _licenseAgreementAccepted;

    public string LicenseAgreementText => LicenseAgreement.LoadText();

    /// <summary>授权类型（购买 / 赠送），未激活时为短横线。</summary>
    public string LicenseTypeDisplay => _licenseService?.LicenseType ?? "—";

    /// <summary>授权签发日期（yyyy-MM-dd），未激活时为空。</summary>
    public string LicenseIssuedAt => _licenseService?.LicenseIssuedAt ?? string.Empty;

    /// <summary>当前生效的授权码原文，未激活时为空。</summary>
    public string? ActivatedCode => _licenseService?.ActivatedCode;

    /// <summary>激活成功后的提示横幅文案（含类型与日期），未激活时为空。</summary>
    public string LicenseSuccessBanner => IsActivated && !string.IsNullOrWhiteSpace(LicenseIssuedAt)
        ? $"已授权 · {LicenseTypeDisplay} · {LicenseIssuedAt}"
        : string.Empty;

    /// <summary>激活状态变化后刷新授权相关的选项列表与提示。</summary>
    partial void OnIsActivatedChanged(bool value)
    {
        OnPropertyChanged(nameof(RecognizerOptions));
        OnPropertyChanged(nameof(SpeechBackendOptions));
        OnPropertyChanged(nameof(CanUseThirdPartyBackends));
        OnPropertyChanged(nameof(KeyStyleLicenseHint));
        OnPropertyChanged(nameof(RecognizerLicenseHint));
        OnPropertyChanged(nameof(SpeechBackendLicenseHint));
        OnPropertyChanged(nameof(WhisperLicenseHint));
        OnPropertyChanged(nameof(LicenseTypeDisplay));
        OnPropertyChanged(nameof(LicenseIssuedAt));
        OnPropertyChanged(nameof(ActivatedCode));
        OnPropertyChanged(nameof(LicenseSuccessBanner));
    }

    public string KeyStyleLicenseHint => IsActivated
        ? "已授权：可选并保存全部键盘风格（年费版 / 标准版 / 旗舰版均支持）。"
        : "轻格经典为默认风格；其他风格可实时预览，保存需购买年费版 / 标准版 / 旗舰版授权。";

    public string RecognizerLicenseHint => CanUseThirdPartyBackends
        ? "旗舰版已授权：可选 Windows Ink、PaddleOCR、双引擎等全部后端。"
        : "仅支持 Windows Ink；PaddleOCR / 双引擎等第三方识别后端需购买旗舰版授权。";

    public string SpeechBackendLicenseHint => CanUseThirdPartyBackends
        ? "旗舰版已授权：可选系统语音或 Whisper 本地模型。"
        : "仅支持 Windows 系统语音（SAPI）；Whisper 等第三方语音后端需购买旗舰版授权。";

    public string WhisperLicenseHint => CanUseThirdPartyBackends
        ? "模型不入库：请运行 tools/fetch-whisper-model.ps1 下载（推荐 ggml-small.bin，约 466 MiB）。"
        : "Whisper 本地模型仅旗舰版授权后可配置；年费版 / 标准版当前设置不会保存。";

    public event EventHandler<bool>? LicenseChanged;

    [RelayCommand]
    private void CopyMachineId()
    {
        if (!string.IsNullOrWhiteSpace(MachineDisplay) && MachineDisplay != "机器码获取失败")
        {
            System.Windows.Clipboard.SetText(MachineDisplay);
        }
    }

    [RelayCommand]
    private void CopyLicenseCode()
    {
        if (!string.IsNullOrWhiteSpace(LicenseCodeInput))
        {
            System.Windows.Clipboard.SetText(LicenseCodeInput);
        }
    }

    [RelayCommand]
    private void ActivateLicense()
    {
        if (_licenseService is null)
        {
            LicenseStatusMessage = "授权服务不可用";
            return;
        }

        if (!LicenseAgreementAccepted)
        {
            LicenseStatusMessage = "请先阅读并勾选同意许可协议";
            return;
        }

        var result = _licenseService.Activate(LicenseCodeInput);
        if (result.IsValid)
        {
            var licenseType = result.Type ?? "—";
            var issuedAt = result.IssuedAt ?? string.Empty;
            LicenseStatusMessage = string.IsNullOrWhiteSpace(issuedAt)
                ? $"授权成功，感谢支持！授权类型：{licenseType}"
                : $"授权成功，感谢支持！授权类型：{licenseType}　授权日期：{issuedAt}";
            // 生效后把输入框回填为实际生效的码，避免出现"框里的码"与"已生效的码"不一致。
            LicenseCodeInput = _licenseService.ActivatedCode ?? LicenseCodeInput;
            LicenseAgreementAccepted = true;
            IsActivated = true;
            LicenseChanged?.Invoke(this, true);
        }
        else
        {
            LicenseStatusMessage = result.Message;
        }
    }

    [RelayCommand]
    private void Save()
    {
        if (!HotkeyParser.TryParse(HotkeyText, out var gesture, out var error) || gesture is null)
        {
            ErrorMessage = error ?? "热键格式无效";
            return;
        }

        if (!gesture.HasModifier)
        {
            ErrorMessage = "全局热键至少需要一个修饰键";
            return;
        }

        if (!HotkeyParser.TryParse(ModeHotkeyText, out var modeGesture) || modeGesture is null || !modeGesture.HasModifier)
        {
            ErrorMessage = "模式切换热键格式无效，且至少需要一个修饰键";
            return;
        }

        var updated = BuildSettings();
        // 视觉类仅未授权时降级：仅默认配色 + 轻格经典可保存（社区版固定钢笔图案）；
        // 第三方后端仅旗舰版可用（社区版恒为 false）。
        var visualDowngraded = !IsActivated && (
            KeyStyle != KeyStyle.Classic
            || IconTone != IconTone.Default);
        var backendDowngraded = !CanUseThirdPartyBackends && (
            Recognizer != RecognizerKind.WindowsInk
            || SpeechBackend != SpeechBackendKind.SystemSpeech
            || !string.IsNullOrWhiteSpace(WhisperModelPath));

        updated.RestrictForLicense(IsActivated, CanUseThirdPartyBackends);
        ErrorMessage = visualDowngraded || backendDowngraded
            ? "已保存免费可用配置；键盘风格 / 图标配色需购买年费版 / 标准版 / 旗舰版授权，"
              + "第三方识别 / 语音后端需购买旗舰版授权后才能保存。"
            : null;

        if (visualDowngraded)
        {
            KeyStyle = updated.KeyStyle;
            IconTone = updated.IconTone;
        }
        if (backendDowngraded)
        {
            Recognizer = updated.Recognizer;
            SpeechBackend = updated.SpeechBackend;
            WhisperModelPath = updated.WhisperModelPath;
        }

        updated.Hotkey = HotkeyParser.Format(gesture);
        updated.ModeSwitchHotkey = HotkeyParser.Format(modeGesture);
        Saved?.Invoke(this, updated.Normalize());
    }

    /// <summary>把当前编辑字段打包成 AppSettings（不校验热键），供保存与实时预览复用。</summary>
    private AppSettings BuildSettings()
    {
        var updated = _original.Clone();
        updated.CandidateCount = CandidateCount;
        updated.EnglishCompletion = EnglishCompletion;
        updated.ChineseAssociation = ChineseAssociation;
        updated.EnglishSuggestionCount = EnglishSuggestionCount;
        updated.EnglishAutoCorrect = EnglishAutoCorrect;
        updated.EnglishSentenceCapitalization = EnglishSentenceCapitalization;
        updated.PadWidth = PadWidth;
        updated.PadHeight = PadHeight;
        updated.Theme = Theme;
        updated.IconTone = IconTone;
        updated.KeyStyle = KeyStyle;
        updated.InjectionMethod = Injection;
        updated.AutoRecognize = AutoRecognize;
        updated.WritingMode = Mode;
        updated.Recognizer = Recognizer;
        updated.PaddleOcrEndpoint = PaddleOcrEndpoint?.Trim() ?? string.Empty;
        updated.SpeechBackend = SpeechBackend;
        updated.SpeechMaxDurationSeconds = SpeechMaxDurationSeconds;
        updated.SpeechResultMode = SpeechResultMode;
        updated.WhisperModelPath = WhisperModelPath?.Trim() ?? string.Empty;
        updated.DefaultInputMode = DefaultInputMode;
        updated.PageKeys = PageKeyMode;
        updated.FuzzyPinyin = new FuzzyPinyinOptions
        {
            ZhZ = FuzzyZhZ,
            ChC = FuzzyChC,
            ShS = FuzzyShS,
            NL = FuzzyNL,
            AnAng = FuzzyAnAng,
            EnEng = FuzzyEnEng,
            InIng = FuzzyInIng,
        };
        updated.KeyboardExpandedInPinyin = KeyboardExpandedInPinyin;
        updated.KeyboardExpandedInStroke = KeyboardExpandedInStroke;
        updated.KeyboardExpandedInEnglish = KeyboardExpandedInEnglish;
        // 按键大小调整为自适应动态计算，设置项已移除；保存时固定回推荐档，避免旧值继续影响布局。
        updated.KeyboardKeySize = KeyboardKeySize.Medium;
        updated.PinyinKeyboardLayout = PinyinKeyboardLayout;
        updated.HookMode = HookMode;
        updated.LockFloatingBall = LockFloatingBall;
        updated.FloatingBallOpacity = FloatingBallOpacity;
        updated.FloatingBallScale = FloatingBallScale;
        updated.FloatingBallShape = FloatingBallShape;
        updated.ShowTrayIcon = ShowTrayIcon;
        updated.AutoStart = AutoStart;
        updated.AutoPopupOnEditText = AutoPopupOnEditText;
        updated.AutoPopupOnMouseClick = AutoPopupOnMouseClick;
        updated.AutoPopupOnTouchClick = AutoPopupOnTouchClick;
        updated.AutoPopupOnCaret = AutoPopupOnCaret;
        updated.AutoPopupOnFocus = AutoPopupOnFocus;
        updated.HideOnFocusLeave = HideOnFocusLeave;
        updated.ShowModeBar = ShowModeBar;
        updated.LogRecognitionTiming = LogRecognitionTiming;

        return updated;
    }

    [ObservableProperty]
    private string? _dictionaryImportMessage;

    /// <summary>导入主流输入法词库（搜狗 scel / 文本 / Rime yaml / JSON）到用户词库。</summary>
    [RelayCommand]
    private void ImportDictionary()
    {
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "导入输入法词库",
                Filter = "支持的词库 (*.scel;*.txt;*.csv;*.yaml;*.yml;*.json)|*.scel;*.txt;*.csv;*.yaml;*.yml;*.json|所有文件 (*.*)|*.*",
                CheckFileExists = true,
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            if (_userDictionary is null)
            {
                DictionaryImportMessage = "用户词库尚未初始化，请重启后重试";
                return;
            }

            var result = DictionaryImportService.Import(dialog.FileName, _userDictionary);
            DictionaryImportMessage = string.Join("\n", result.MessageLines);
        }
        catch (Exception ex)
        {
            DictionaryImportMessage = $"导入失败：{ex.Message}";
        }
    }

    /// <summary>导出用户词库（拼音 / 英文）为 JSON 文件，便于换机迁移。仅导出用户自学习/导入的词条。</summary>
    [RelayCommand]
    private void ExportDictionary(string kind)
    {
        var isEnglish = string.Equals(kind, "english", StringComparison.OrdinalIgnoreCase);
        var source = isEnglish ? _englishDictionary?.Path : _userDictionary?.Path;
        var label = isEnglish ? "英文" : "拼音";

        try
        {
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
            {
                DictionaryImportMessage = $"{label}用户词库文件尚不存在（还没有学习或导入过词条）";
                return;
            }

            var dialog = new SaveFileDialog
            {
                Title = $"导出{label}用户词库",
                FileName = isEnglish ? "user-english.json" : "user-pinyin.json",
                Filter = "JSON 词库 (*.json)|*.json",
                OverwritePrompt = true,
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            File.Copy(source, dialog.FileName, overwrite: true);
            DictionaryImportMessage = $"已导出{label}用户词库到 {dialog.FileName}";
        }
        catch (Exception ex)
        {
            DictionaryImportMessage = $"导出失败：{ex.Message}";
        }
    }

    /// <summary>关于页显示的版本信息。</summary>
    public string AppVersion => HandwritingIme.Core.Services.AppVersion.Current;

    public string SettingsFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        SettingsService.AppDataFolderName,
        "settings.json");

    private static readonly JsonSerializerOptions BackupJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    /// <summary>导出当前保存的设置（settings.json 原样复制）。</summary>
    [RelayCommand]
    private void ExportSettings()
    {
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "导出轻格手写设置",
                FileName = $"LitheTouch-settings-{DateTime.Now:yyyyMMdd}.json",
                Filter = "JSON 设置文件 (*.json)|*.json",
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var json = JsonSerializer.Serialize(_original.Normalize(), BackupJsonOptions);
            File.WriteAllText(dialog.FileName, json);
            ErrorMessage = $"已导出到 {dialog.FileName}";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"导出失败：{ex.Message}";
        }
    }

    /// <summary>从 JSON 导入设置，校验后立即生效。</summary>
    [RelayCommand]
    private void ImportSettings()
    {
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "导入轻格手写设置",
                Filter = "JSON 设置文件 (*.json)|*.json",
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var imported = JsonSerializer.Deserialize<AppSettings>(
                File.ReadAllText(dialog.FileName), BackupJsonOptions);
            if (imported is null)
            {
                ErrorMessage = "文件不是有效的设置 JSON";
                return;
            }

            var normalized = imported.Normalize();
            normalized.RestrictForLicense(IsActivated, CanUseThirdPartyBackends);
            ErrorMessage = IsActivated
                ? CanUseThirdPartyBackends
                    ? "导入成功，设置已生效"
                    : "导入成功；当前授权不含第三方后端，识别 / 语音已回退为 Windows Ink / 系统语音。"
                : "导入成功；未授权项目已回退为轻格经典 / Windows Ink / 系统语音。";
            Saved?.Invoke(this, normalized);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"导入失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private void Cancel() => Cancelled?.Invoke(this, EventArgs.Empty);

    public void SetHotkey(HotkeyGesture gesture)
    {
        NmCompat.ThrowIfNull(gesture);

        HotkeyText = HotkeyParser.Format(gesture);
        ErrorMessage = null;
    }

    public void SetModeHotkey(HotkeyGesture gesture)
    {
        NmCompat.ThrowIfNull(gesture);

        ModeHotkeyText = HotkeyParser.Format(gesture);
        ErrorMessage = null;
    }
}
