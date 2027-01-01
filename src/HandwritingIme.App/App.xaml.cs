using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;
using HandwritingIme.App.Interop;
using HandwritingIme.App.Recognizers;
using HandwritingIme.App.Services;
using HandwritingIme.App.ViewModels;
using HandwritingIme.App.Views;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Recognizers;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App;

/// <summary>
/// 应用启动与组装：设置 → 主题 → 识别器 → 手写板 → 托盘 → 热键 → 键盘钩子。
/// 所有平台相关服务都在这里被组合，ViewModel 只依赖抽象（IRecognizer / TextCommitService）。
///
/// 启动加固原则：托盘、悬浮球、热键、语音、Windows Ink 探测、主题 / 键盘资源都属于
/// “可选能力”，任何一项初始化失败都只记录 error.log + 提示，不终止进程；
/// 只有连主面板都建不出来时才走“详情窗 + 干净退出”。
/// </summary>
public partial class App : Application
{
    private const string MutexName = @"Local\HandwritingIme.SingleInstance";

    private readonly List<string> _startupWarnings = new();

    private Mutex? _singleInstanceMutex;
    private SettingsService _settingsService = null!;
    private AppSettings _settings = new();
    private TrayService? _tray;
    private UpdateService? _updateService;
    private HotkeyService? _hotkey;
    private HotkeyService? _modeHotkey;
    private KeyboardHook? _keyboardHook;
    private MouseClickHook? _mouseClickHook;
    private int _popupProbeGeneration;

    // 收起抑制：手指/鼠标正按在面板内，或刚成功上屏后的短暂静默期，
    // 全局点击钩子与焦点 watcher 都不得收起面板（避免点候选字误关板）。
    private int _padInteractDepth;
    private long _padInteractAt;
    private const int CommitHideQuietMs = 900;
    private const int PadInteractMaxMs = 3000;
    private TextCommitService _commitService = null!;
    private IRecognizer _recognizer = null!;
    private SpeechInputController? _speechController;
    private PadViewModel _padViewModel = null!;
    private HandwritingPadWindow? _pad;
    private FloatingBallWindow? _ball;
    private UserPinyinDictionary? _userDictionary;
    private UserEnglishDictionary? _englishDictionary;
    private ILicenseService _licenseService = null!;
    private DispatcherTimer? _focusWatcher;
    // 闲时隐藏悬浮球：托盘菜单开关控制，计时到点只隐藏球，不改用户的显示设置。
    private DispatcherTimer? _ballIdleTimer;
    private bool _ballHiddenByIdle;
    private const int BallIdleHideSeconds = 60;
    private IntPtr _lastAutoPopupHandle;
    // 「焦点离开文本框自动收起」只在确实见过输入焦点进入文本框后才触发，
    // 避免手写板由悬浮球 / 热键打开时被随便点一下别处就立刻关掉。
    private bool _watcherSawTextTarget;
    // 弹出时命中的输入目标进程，用于焦点 watcher 收起兜底：只有焦点跨进程才算真的离开。
    private uint _autoPopupTargetPid;
    // 最近一次输入意图的点击位置；「显示在点击位置」开启时用于把面板重新定位到当前输入框。
    private int _autoPopupX;
    private int _autoPopupY;
    private bool _padVisible;

    // 已命中的输入区域短时缓存：同一输入框里连续点击时直接放行，跳过昂贵的 UIA
    // 从点反查（WorkBuddy 每次能到几百毫秒）。只在进程、窗口类和矩形都吻合时命中，
    // 且 2 秒过期、最多 8 条，避免面板移动 / 切换窗口后沿用旧位置造成误弹。
    private sealed record InputRegionCache(uint Pid, string WindowClass, int Left, int Top,
        int Right, int Bottom, long ExpiresAt);
    private readonly LinkedList<InputRegionCache> _inputRegions = new();
    // 预热线程可能提前 1~2 秒就把矩形缓存好，TTL 太短会在点击前失效。
    // 30 秒足够覆盖一次连续输入，且进程/矩形双重约束仍避免陈旧误弹。
    private const long InputRegionTtlMs = 30000;
    private const int InputRegionMax = 16;

    // 最近一次真实鼠标点击命中的窗口进程：自家窗口排除与上屏前台竞态判定的共同依据。
    private uint _lastClickPid;

    // 输入区域预热：FromPoint 在 Chromium（WorkBuddy）上单次可达 1.2 秒，
    // 放在点击同步路径上就是"点了很久才弹"。改为鼠标移动时在一个专用 STA 后台
    // 线程上提前做 FromPoint，把命中矩形写入 _inputRegions；等真正点击时直接读
    // 缓存（微秒级）。预热不阻塞 UI，也不参与弹板判断，纯粹是"提前把慢活干完"。
    private Thread? _warmupThread;
    private readonly System.Collections.Concurrent.BlockingCollection<(int X, int Y)> _warmupQueue = new();
    private long _lastWarmupAt;
    private const long WarmupIntervalMs = 120;

    // 非模态设置窗口：打开期间写字板保持显示，视觉设置实时预览；关闭时提交或回滚。
    private Views.SettingsWindow? _settingsWindow;
    private AppSettings? _settingsBeforePreview;

    public App()
    {
        // 在构造函数里安装：XAML 加载 / 启动参数阶段的异常也能落盘并弹出可复制的详情窗。
        CrashHandler.Install(this);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        try
        {
            base.OnStartup(e);

            // Win7 SP1 上 .NET 4.8 默认 TLS 可能停留在 1.0，Gitee / GitHub API 与
            // 安装包下载均要求 TLS 1.2；必须在任何网络请求之前开启。
            try
            {
                System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
            }
            catch (Exception)
            {
                // 平台不支持时保留系统默认。
            }

            // Win7 软件渲染下 60ms 键帽下沉动画无法稳定出帧，改用即时加深色反馈；
            // Win8+ 保留默认浅加深蒙层与原有下沉动画，外观与交互不变。
            ConfigureWin7PressFeedback();

            // 更新助手模式：只等待旧进程退出、静默安装、拉起新版，不初始化输入法。
            if (e.Args.Length > 0 && string.Equals(e.Args[0], "--apply-update", StringComparison.OrdinalIgnoreCase))
            {
                _ = UpdateHelper.RunAsync(e.Args).ContinueWith(
                    task =>
                    {
                        if (task.IsFaulted)
                        {
                            ErrorLog.AppendException("更新助手异常", task.Exception ?? new Exception("未知错误"));
                        }

                        Dispatcher.BeginInvoke(new Action(Shutdown));
                    },
                    TaskScheduler.Default);
                return;
            }

            InitializeApplication();
        }
        catch (Exception ex)
        {
            // 核心组件（设置 / 上屏 / 手写板）无法构建：展示完整详情后干净退出，
            // 不再让 WPF 弹只有一行 ExceptionWrapper 的系统对话框。
            CrashHandler.Report("应用启动失败", ex, showWindow: true);
            CrashHandler.ShutdownAfterReport(1);
        }
    }

    /// <summary>
    /// Win7（6.1）按下态用即时加深蒙层替代短 Storyboard；画刷在窗口创建前替换，
    /// 后续所有键帽模板通过 DynamicResource 读取，无需按系统维护两套模板。
    /// </summary>
    private void ConfigureWin7PressFeedback()
    {
        if (!OsCompat.IsWin7)
        {
            return;
        }

        var brush = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromArgb(0x40, 0x00, 0x00, 0x00));
        brush.Freeze();
        Resources["KeyPressOverlayBrush"] = brush;
        Resources["KeyPressBdOpacity"] = 1.0;
    }

    private static long _lastTouchAt;

    /// <summary>
    /// 触摸时隐藏光标与 ToolTip：全应用已去除 Cursor="Hand"，
    /// 窗口级 Cursor=None 可继承到子按钮，避免触摸时指针与「关闭」等气泡干扰。
    /// 鼠标活动后恢复默认样式。
    /// </summary>
    private static void RegisterTouchCursorSuppression()
    {
        // 类处理器只用于隐藏触摸时的手型光标；即使注册失败也绝不能阻断应用启动。
        try
        {
            EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewTouchDownEvent,
                new EventHandler<TouchEventArgs>((sender, _) =>
                {
                    if (sender is Window window)
                    {
                        Volatile.Write(ref _lastTouchAt, NmCompat.TickCount64);
                        window.Cursor = System.Windows.Input.Cursors.None;
                        System.Windows.Controls.ToolTipService.SetIsEnabled(window, false);
                    }
                }));

            EventManager.RegisterClassHandler(typeof(Window), UIElement.MouseMoveEvent,
                new MouseEventHandler((sender, e) =>
                {
                    if (sender is Window window && window.Cursor == System.Windows.Input.Cursors.None
                        && NmCompat.TickCount64 - Volatile.Read(ref _lastTouchAt) > 400
                        && e.StylusDevice is null)
                    {
                        window.Cursor = null;
                        System.Windows.Controls.ToolTipService.SetIsEnabled(window, true);
                    }
                }));
        }
        catch (ArgumentException)
        {
            // 不同 WPF 版本的 RoutedEvent 委托类型可能有差异，忽略即可，不影响主流程。
        }
    }

    private void InitializeApplication()
    {
        RegisterTouchCursorSuppression();

        _singleInstanceMutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "轻格手写（LitheTouch）已经在运行，请在系统托盘查看图标。",
                "轻格手写",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        _settingsService = new SettingsService();
        TryStartupStep("读取设置", () => _settings = _settingsService.Load());

        // 授权状态先于识别器/语音/皮肤读取：未激活时强制回到免费可用配置，
        // 防止旧 settings.json 中残留的授权功能继续生效。
#if OFFICIAL_LICENSE
        TryStartupStep("读取授权状态", () => _licenseService = new LicenseService());
#else
        TryStartupStep("读取授权状态", () => _licenseService = new CommunityLicenseService());
#endif
        _settings.RestrictForLicense(
            _licenseService?.IsActivated ?? false,
            _licenseService?.CanUseThirdPartyBackends ?? false);

        // 开机启动：默认开启，首次运行/升级后按设置同步注册表 Run 项。
        // 开启但旧值失效（无引号 / 内部程序集名 / 指向不存在的路径）时重新写入纠正。
        if (_settings.AutoStart && !AutoStartService.IsConfiguredCorrectly())
        {
            AutoStartService.Apply(true);
        }
        else if (!_settings.AutoStart)
        {
            AutoStartService.Apply(false);
        }

        // 先确定按键皮肤，再解析「自动」主题：皮肤字典只定义 Skin* 资源名，
        // 不依赖主题字典先加载；按顺序各应用一次，避免启动时重复重建自动配色。
        ApplyKeyStyle(_settings.KeyStyle);
        ApplyTheme(_settings.Theme);
        AccentColorService.Apply(_settings.IconTone);

        _updateService = new UpdateService();
        _commitService = new TextCommitService();
        // 常驻记录前台窗口：托盘 / 悬浮球打开面板时也能拿到正确的上屏目标。
        TryStartupStep("启动前台窗口跟踪", () => _commitService.StartTracking());

        if (!TryStartupStep("创建识别器", () => _recognizer = RecognizerFactory.Create(_settings.Recognizer, _settings.PaddleOcrEndpoint)))
        {
            // 工厂本身失败时回退到 Windows Ink（它的构造函数内部已捕获异常，不会二次抛出）。
            _recognizer = new WindowsInkRecognizer();
        }

        if (!TryStartupStep("创建语音控制器", () => _speechController = CreateSpeechController()))
        {
            // 语音是可选功能：控制器为 null 时面板显示“语音不可用”，其余输入方式不受影响。
            _speechController = null;
        }

        LoadUserDictionaries();

        // 授权：无试用期。启动时不阻断基础输入，仅决定水印与授权功能是否开放。
        _padViewModel = new PadViewModel(
            _recognizer,
            () => _settings,
            _commitService,
            pinyinLexicon: null,
            strokeEngine: null,
            userDictionary: _userDictionary,
            englishLexicon: null,
            englishDictionary: _englishDictionary,
            speech: _speechController);
        _padViewModel.ApplySettings(_settings);
        if (_licenseService is not null)
        {
            _padViewModel.IsActivated = _licenseService.IsActivated;
        }
        _padViewModel.HideRequested += (_, _) => HidePad();
        _padViewModel.SettingsRequested += (_, _) => OpenSettings();
        _padViewModel.UserActivityRequested += (_, _) => NotifyBallActivity();
        _padViewModel.SettingsPersistRequested += (_, _) =>
        {
            _settingsService.Save(_settings);
            // 右键菜单改「自动弹出 / 点击外部收起」后立即生效，不必重开设置。
            UpdateFocusWatcher();
            if (_settings.AutoPopupOnEditText)
            {
                StartInputRegionWarmup();
            }
        };
        _padViewModel.DiagnosticLog = ErrorLog.AppendLine;

        if (!TryStartupStep("创建手写板窗口", CreatePadWindow))
        {
            // 面板是主界面，但进程仍然保留：托盘可以退出，热键可以重试，日志里有完整堆栈。
            _pad = null;
        }

        // 钩子必须在托盘 / 悬浮球之前创建：悬浮球点击会走 ShowPad → UpdateKeyboardHook。
        if (!TryStartupStep("创建键盘监听", CreateKeyboardHook))
        {
            _keyboardHook = null;
        }

        TryStartupStep("创建鼠标点击监听", CreateMouseClickHook);

        CreateTray();

        TryStartupStep("创建悬浮球", CreateFloatingBall);

        CreateHotkeys();
        UpdateFocusWatcher();
        ConfigureBallIdleTimer();

        FlushStartupWarnings();

        try
        {
            var sinceProcessStart = (long)(DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds;
            ErrorLog.AppendLine($"[启动] 初始化完成，自进程启动 {sinceProcessStart}ms");
        }
        catch (Exception)
        {
            // 仅诊断日志，取不到启动时间不影响运行。
        }

        _ = CheckRecognizerAsync();
        _ = CheckSpeechAsync();
        LoadInputDataAsync();
        _ = CheckUpdateOnStartupAsync();

        if (_settings.ShowPadOnStartup)
        {
            ShowPad(captureTarget: false);
        }
    }

    private void CreatePadWindow()
    {
        var sw = Stopwatch.StartNew();
        var pad = new HandwritingPadWindow(_padViewModel);
        pad.SourceInitialized += (_, _) => _commitService.PadHandle = WindowInterop.GetHandle(pad);
        _pad = pad;
        var constructMs = sw.ElapsedMilliseconds;

        // 预创建原生窗口句柄（对齐多文：弹板窗口常驻、弹板只 ShowWindow）。
        // WPF 窗口的 HWND 默认延迟到第一次 Show() 才创建，注册窗口类 + DWM 关联 +
        // 非激活样式这笔开销会叠在"首次点击弹板"上，是冷启动慢的主因之一。
        // EnsureHandle 把 HWND 创建前移到启动阶段：不显示窗口、不触发 OnPadShown，
        // 无副作用；失败则悄悄降级（仍保持原来的"首次显示时创建"行为）。
        try
        {
            _ = new System.Windows.Interop.WindowInteropHelper(pad).EnsureHandle();
            ErrorLog.AppendLine($"[预热] 手写板 HWND 预创建成功（窗口构建 {constructMs}ms，句柄 {sw.ElapsedMilliseconds - constructMs}ms），handle={WindowInterop.GetHandle(pad)}");
        }
        catch (Exception ex)
        {
            ErrorLog.AppendLine($"[预热] 手写板 HWND 预创建失败（降级为首次显示时创建）：{ex.Message}");
        }

        // 可视树离屏预热：首次 Show 的布局 / 分层窗口首次合成约 130~170ms，空闲时先做掉，
        // 用户点悬浮球/热键弹板时只 ShowWindow，避免"点了要等一下才出来"。
        // 用 Normal 优先级而不是 ApplicationIdle：排队在首帧 Render 之前执行，
        // 这段 100ms 级开销发生在悬浮球真正显示出来之前，用户看到球后不会再卡一下。
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_pad is null || _padVisible || _pad.IsVisible)
            {
                return;
            }

            var prewarm = Stopwatch.StartNew();
            _pad.PrewarmVisual();
            ErrorLog.AppendLine($"[预热] 手写板可视树离屏预热完成，耗时 {prewarm.ElapsedMilliseconds}ms");
        }), DispatcherPriority.Normal);
    }



    private void CreateKeyboardHook()
    {
        var hook = new KeyboardHook(Dispatcher);
        hook.Filter = ShouldSwallowKey;
        hook.KeyEvent += OnKeyboardHookKey;
        _keyboardHook = hook;
    }

    private void CreateTray()
    {
        if (!TryStartupStep("创建托盘图标", () =>
            {
                var tray = TrayService.TryCreate(_settings.Hotkey, out var error, _settings.IconTone, _settings.FloatingBallIcon);
                if (tray is null)
                {
                    // 托盘是可选能力：图标 / 句柄失败时静默跳过，热键与悬浮球照常工作。
                    _tray = null;
                    if (!string.IsNullOrEmpty(error))
                    {
                        // error 是 out string?，此处 IsNullOrEmpty 已判空，lambda 内流分析未传播。
                        _startupWarnings.Add(error!);
                        ErrorLog.AppendLine(error!);
                    }

                    return;
                }

                tray.SetTrayVisible(_settings.ShowTrayIcon);
                tray.SetIdleHideEnabled(_settings.IdleHideFloatingBall);
                tray.TogglePadRequested += (_, _) => TogglePad(captureTarget: false);
                tray.IdleHideToggleRequested += (_, _) => ToggleIdleHideFromTray();
                tray.SettingsRequested += (_, _) => OpenSettings();
                tray.UpdateRequested += (_, _) => _ = UpdateFromMenuAsync();
                tray.ExitRequested += (_, _) => ExitApplication();
                _tray = tray;
            }))
        {
            _tray = null;
        }
    }

    private void CreateHotkeys()
    {
        TryStartupStep("注册呼出热键", () =>
        {
            var hotkey = new HotkeyService();
            hotkey.HotkeyPressed += (_, _) => TogglePad(captureTarget: true);

            // 注册冲突不是异常，只是呼出方式少了一种；提示写在托盘与状态栏。
            var registration = hotkey.Register(HotkeyParser.Parse(_settings.Hotkey));
            if (!registration.Success)
            {
                _tray?.ShowStatus(registration.Message);
                _padViewModel.SetStatus(registration.Message);
            }

            _hotkey = hotkey;
        });

        TryStartupStep("注册模式切换热键", () =>
        {
            var modeHotkey = new HotkeyService();
            modeHotkey.HotkeyPressed += (_, _) =>
            {
                if (!_padVisible)
                {
                    ShowPad(captureTarget: true);
                }

                _padViewModel.CycleInputMode();
            };

            var registration = modeHotkey.Register(HotkeyParser.Parse(_settings.ModeSwitchHotkey));
            if (!registration.Success)
            {
                _tray?.ShowStatus(registration.Message);
            }

            _modeHotkey = modeHotkey;
        });
    }

    private void LoadUserDictionaries()
    {
        string? userDictionaryError = null;
        try
        {
            _userDictionary = new UserPinyinDictionary(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LitheTouch",
                "user-pinyin.json"));
            if (!_userDictionary.Load() && _userDictionary.LastError is not null)
            {
                userDictionaryError = _userDictionary.LastError;
            }

            _englishDictionary = new UserEnglishDictionary(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LitheTouch",
                "user-english.json"));
            if (!_englishDictionary.Load() && _englishDictionary.LastError is not null)
            {
                userDictionaryError = string.IsNullOrEmpty(userDictionaryError)
                    ? _englishDictionary.LastError
                    : userDictionaryError + "\n" + _englishDictionary.LastError;
            }
        }
        catch (Exception ex)
        {
            // 用户词库只是“记住常用词”，读不出来就用内置词库。
            CrashHandler.Report("加载用户词库失败", ex, showWindow: false);
            userDictionaryError = "用户词库加载失败，已使用默认词库（详见 error.log）";
        }

        if (userDictionaryError is not null)
        {
            _startupWarnings.Add(userDictionaryError);
        }
    }

    /// <summary>执行一个启动步骤；失败时只记录降级原因，不中断启动。</summary>
    private bool TryStartupStep(string step, Action action)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            action();
            // 只记录明显拖慢启动的步骤，日志保持轻量；用于定位「启动后头几秒发涩」。
            if (sw.ElapsedMilliseconds >= 25)
            {
                ErrorLog.AppendLine($"[启动] {step} 耗时 {sw.ElapsedMilliseconds}ms");
            }

            return true;
        }
        catch (Exception ex)
        {
            CrashHandler.Report($"启动降级：{step}", ex, showWindow: false);
            _startupWarnings.Add($"{step}失败：{Shorten(ex.Message)}（已跳过）");
            return false;
        }
    }

    private void ApplyTheme(ThemeMode theme)
    {
        if (!ThemeService.Apply(theme, _settings.KeyStyle))
        {
            _startupWarnings.Add("主题资源加载失败，已沿用默认主题（详见 error.log）");
        }
    }

    private void ApplyKeyStyle(KeyStyle style)
    {
        if (!KeyStyleService.Apply(style))
        {
            _startupWarnings.Add("按键皮肤加载失败，已沿用经典实体（详见 error.log）");
        }
    }

    private void FlushStartupWarnings()
    {
        if (_startupWarnings.Count == 0)
        {
            return;
        }

        var summary = string.Join("；", _startupWarnings);
        _tray?.ShowStatus(summary);
        _padViewModel.SetStatus(summary);

        if (_pad is null)
        {
            // 连手写板都建不起来时，用户没有别的入口，这里给一次（非崩溃）提醒；
            // 仅托盘失败则保持静默，只在手写板状态栏提示一次。
            MessageBox.Show(
                summary + "\n\n完整堆栈见 %APPDATA%\\LitheTouch\\error.log。",
                "轻格手写 - 部分功能不可用",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private static string Shorten(string message)
    {
        var single = message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return single.Length <= 80 ? single : single[..80] + "…";
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // 每一步独立兜底：某一项释放异常不能跳过后续钩子 / 托盘 / 互斥体清理，
        // 否则残留的全局钩子或托盘图标会在进程退出瞬间触发 Win7 系统崩溃提示。
        static void Safe(string name, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                ErrorLog.AppendException($"退出清理失败（{name}）", ex);
            }
        }

        Safe("停止上屏跟踪", () => _commitService?.StopTracking());
        Safe("停止预热队列", () => _warmupQueue.CompleteAdding());
        Safe("停止焦点监听", () => _focusWatcher?.Stop());
        Safe("停止悬浮球计时器", () => _ballIdleTimer?.Stop());
        Safe("释放语音", () => _speechController?.Dispose());
        Safe("卸载键盘钩", () => _keyboardHook?.Dispose());
        Safe("卸载鼠标钩", () => _mouseClickHook?.Dispose());
        Safe("释放热键", () => _hotkey?.Dispose());
        Safe("释放模式热键", () => _modeHotkey?.Dispose());
        Safe("关闭悬浮球菜单", () => _ball?.CloseMenu());
        Safe("关闭悬浮球", () => _ball?.Close());
        Safe("释放托盘", () => _tray?.Dispose());
        Safe("释放单实例锁", () =>
        {
            try
            {
                _singleInstanceMutex?.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // 部分退出路径（例如更新助手触发的关闭）不在创建互斥体的线程上执行
                // OnExit，ReleaseMutex 会抛「从不同步的代码块中调用」；进程退出本身
                // 就会释放内核对象，这里只需继续 Dispose，不再往日志里写假异常。
            }

            _singleInstanceMutex?.Dispose();
        });

        try
        {
            _padViewModel?.FlushDictionaries();
            Services.ErrorLog.Flush();
        }
        catch (Exception)
        {
            // 退出路径上的异常不影响进程结束。
        }

        base.OnExit(e);
    }

    private void TogglePad(bool captureTarget)
    {
        if (_padVisible)
        {
            HidePad();
        }
        else
        {
            ShowPad(captureTarget);
        }
    }

    /// <summary>
    /// positionNearCursor 为 null 时一律跟随"显示在点击位置"开关：
    /// 开→每次都定位到点击处，关→保留手动拖动位置。所有弹出入口都走这里，
    /// 避免托盘 / 热键 / 悬浮球等路径绕过设置。
    /// </summary>
    private void ShowPad(bool captureTarget, bool? positionNearCursor = null, int followX = -1, int followY = -1)
    {
        // 任何弹出入口（点击文本框 / 热键 / 悬浮球 / 托盘）都算一次输入活动。
        NotifyBallActivity();
        if (_pad is null)
        {
            return;
        }

        var nearCursor = positionNearCursor ?? _settings.ShowPadAtClickPosition;

        try
        {
            if (captureTarget)
            {
                // 必须在手写板显示之前记录前台窗口，它就是上屏目标。
                // 注意：这里只更新上屏目标，绝不设置 _watcherSawTextTarget / _autoPopupTargetPid。
                // 那两个标记专属于「检测到输入意图而自动弹出」，是 focus watcher 跨进程收起的开关。
                // 手动弹板（悬浮球 / 托盘 / 热键）抓到的前台窗口只是「此刻恰好在前台」的任意程序
                // （实测抓到过 pid=16852 微软电脑管家、pid=11680 向日葵），用户开板后焦点立刻跳到
                // 别的进程/任务栏按钮，400ms 后 watcher 就会判成「跨进程焦点离开」把面板秒收——
                // 这就是「刚启动点悬浮球，面板弹出又立刻关闭」的根因。
                // 手动弹板的收起只由「再次点悬浮球/托盘/热键」或「点击非输入区」负责。
                _commitService.CaptureForegroundWindow();
            }

            _commitService.PadHandle = WindowInterop.GetHandle(_pad);
            _padViewModel.RefreshTargetHint();
            // followX/Y 是面板已显示时点击的新输入框坐标：精确跟随到该点；
            // 否则按光标位置定位（首次弹出 / 热键 / 托盘）。
            if (followX >= 0 && followY >= 0)
            {
                _pad.ShowPadAt(followX, followY);
            }
            else
            {
                _pad.ShowPad(nearCursor);
            }

            _padVisible = true;
            UpdateKeyboardHook();
        }
        catch (Exception ex)
        {
            CrashHandler.Report("显示手写板失败", ex, showWindow: false);
            _padViewModel.SetStatus($"显示手写板失败：{ex.Message}");
        }
    }

    /// <summary>面板内按下：交互锁 +1，抑制这段时间的自动收起。</summary>
    public void BeginPadInteraction()
    {
        Interlocked.Increment(ref _padInteractDepth);
        Volatile.Write(ref _padInteractAt, NmCompat.TickCount64);
    }

    /// <summary>面板内抬起 / 取消：交互锁 -1。</summary>
    public void EndPadInteraction()
    {
        var value = Interlocked.Decrement(ref _padInteractDepth);
        if (value < 0)
        {
            Interlocked.Exchange(ref _padInteractDepth, 0);
        }
    }

    /// <summary>
    /// 是否应抑制自动收起：手指正按在面板内，或最近一次成功上屏尚在静默期内。
    /// 由全局点击钩子和焦点 watcher 的共同收起路径调用。
    /// </summary>
    private bool ShouldSuppressHide()
    {
        if (Volatile.Read(ref _padInteractDepth) > 0)
        {
            // 超时兜底：若 TouchUp/Cancel 因异常未到，避免锁永久卡住导致面板不收起。
            var held = NmCompat.TickCount64 - Volatile.Read(ref _padInteractAt);
            if (held < PadInteractMaxMs)
            {
                return true;
            }

            Interlocked.Exchange(ref _padInteractDepth, 0);
        }

        var lastCommit = _padViewModel?.LastCommitTicks ?? 0;
        return lastCommit != 0 && NmCompat.TickCount64 - lastCommit < CommitHideQuietMs;
    }

    private void HidePad()
    {
        try
        {
            _pad?.HidePad();
            _padViewModel?.FlushDictionaries();
            _padVisible = false;
            _keyboardHook?.Stop();
            // 关闭时清空「输入意图弹板」标记：否则自动弹板留下的标记会残留到下一次
            // 手动弹板（悬浮球/托盘/热键），让 focus watcher 把手动面板误判成可跨进程收起。
            _watcherSawTextTarget = false;
            _autoPopupTargetPid = 0;
            _lastAutoPopupHandle = IntPtr.Zero;
        }
        catch (Exception ex)
        {
            CrashHandler.Report("隐藏手写板失败", ex, showWindow: false);
        }
    }

    /// <summary>按设置与面板可见性决定是否安装钩子；隐藏时必须立即卸载。</summary>
    private void UpdateKeyboardHook()
    {
        if (_keyboardHook is null)
        {
            return;
        }

        try
        {
            if (KeyboardHookPolicy.ShouldInstall(_settings.HookMode, _padVisible))
            {
                // 安装失败（例如 UI 线程刚启动词库加载时句柄创建被抢占）要明确告诉用户，
                // 否则表现就是“面板在、键盘打字没反应”。
                if (!_keyboardHook.Start())
                {
                    _padViewModel.SetStatus("键盘监听启动失败：拼音 / 笔画 / 英文暂时无法用键盘输入");
                    _tray?.ShowStatus("键盘监听启动失败，请重启程序");
                }
            }
            else
            {
                _keyboardHook.Stop();
            }
        }
        catch (Exception ex)
        {
            // 钩子失败只影响物理键盘输入，虚拟键盘仍然可用。
            CrashHandler.Report("键盘监听启停失败", ex, showWindow: false);
            _padViewModel.SetStatus("键盘监听异常：可用虚拟键盘继续输入");
        }
    }

    private void CreateMouseClickHook()
    {
        var hook = new MouseClickHook();
        hook.LeftButtonDown += OnMouseLeftButtonDown;
        // 低级鼠标钩子先于目标窗口的 WM_LBUTTONUP 触发：不能立即复位拖动状态，
        // 否则会把正常单击 / 拖动的状态提前清掉（Win7 上即使排到 Input 优先级也会抢在
        // 窗口消息之前，表现为悬浮球 / 手写板拖不动、单击无反应）。延迟一小段时间再兜底。
        hook.LeftButtonUp += (_, _) => ScheduleGlobalLeftUpReset();
        hook.Moved += OnMouseMoved;
        // 输入区域预热只服务于「点击输入框自动弹出」：关闭该功能的用户不需要
        // 后台线程每 3 秒对光标所在窗口做一次 UIA 查询（Chromium 上单次可达 1 秒，
        // 会连带拖慢前台应用的界面响应）。
        if (_settings.AutoPopupOnEditText)
        {
            StartInputRegionWarmup();
        }
        if (!hook.Start())
        {
            ErrorLog.AppendLine($"鼠标点击钩子安装失败（Win32Error={hook.LastError}），点击输入框自动弹出不可用");
            _startupWarnings.Add("点击输入框自动弹出不可用（鼠标钩子安装失败）");
            _mouseClickHook = null;
            return;
        }

        _mouseClickHook = hook;
    }

    private DispatcherTimer? _globalLeftUpResetTimer;

    /// <summary>
    /// 全局左键抬起的兜底复位：延迟 150ms 后执行，保证目标窗口先处理完自己的
    /// WM_LBUTTONUP；若此时左键又按下（开始下一次点击 / 拖动）则跳过，避免误清状态。
    /// </summary>
    private void ScheduleGlobalLeftUpReset()
    {
        var timer = _globalLeftUpResetTimer;
        if (timer is null)
        {
            timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(150),
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if ((NativeMethods.GetAsyncKeyState(0x01) & 0x8000) != 0)
                {
                    return;
                }

                _pad?.NotifyGlobalLeftButtonUp();
                _ball?.NotifyGlobalLeftButtonUp();
            };
            _globalLeftUpResetTimer = timer;
        }

        timer.Stop();
        timer.Start();
    }

    /// <summary>
    /// 多文式路线：全局钩子只负责识别「用户真的点了鼠标 / 触屏」，
    /// 是否属于输入意图交给点击之后的插入符 / 焦点判断，不依赖单一 UIA 控件类型。
    /// 焦点仍在输入框但手写板被手动关掉，再点一次输入框也会重新弹出。
    /// </summary>
    private void OnMouseLeftButtonDown(object? sender, MouseClickEventArgs e)
    {
        // 悬浮球右键菜单：点菜单任意位置之外就关闭（无激活窗口不会因失焦自动关）。
        // 必须放在所有提前 return 之前，否则关闭自动弹出时菜单会关不掉。
        if (_ball is { IsMenuOpen: true } && !_ball.IsPointInMenu(e.X, e.Y))
        {
            _ball.CloseMenu();
        }

        // 同步记录点击命中的窗口进程。WindowFromPoint 是微秒级 Win32 调用，放在
        // 钩子回调里不拖慢点击；同时供自家窗口排除与上屏前台竞态判定复用。
        var clickHwnd = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = e.X, Y = e.Y });
        _lastClickPid = 0;
        if (clickHwnd != IntPtr.Zero)
        {
            NativeMethods.GetWindowThreadProcessId(clickHwnd, out _lastClickPid);
        }

        // 关键：按下瞬间同步排除自己的所有窗口（悬浮球 / 设置窗口及其下拉 Popup / 手写板），
        // 不能只靠异步判断。复用上面 WindowFromPoint 取到的 _lastClickPid，不重复调用。
        // 之前只在 _padVisible==true 分支排除，导致两类问题：
        //  1) 点设置里的配色下拉：Popup 属于本进程，却仍启动自动弹板轮询 → PostToUi 把
        //     UIA 探测重活切到 UI 线程、反复探测自身 → 鼠标异常卡顿、无法操作；
        //  2) 点悬浮球开板：悬浮球自己 TogglePad 开板，钩子同时启动弹板轮询 → 一个开一个关，
        //     表现为手写板刚弹出就退出。
        // 拖动手写板同理：按下点在自己面板上，若不当场排除，异步延迟后面板已移走、原坐标
        // 落到外部非输入区 → 被误判"点空白处"而收起，这就是拖面板会退出的根因。
        if (_lastClickPid != 0 && _lastClickPid == NmCompat.ProcessId)
        {
            return; // 点在手写板 / 悬浮球 / 设置窗口上，交给它们自己处理。
        }

        // 只有点击「外部窗口」才可能造成前台竞态需要等待稳定；点击自家 NOACTIVATE
        // 面板键帽不会抢前台，若也记录就会让每次点键上屏都白白多等 15ms（实测
        // 0.42ms → 16.68ms），这是连续打字粘滞感的残留来源。放在自家窗口排除之后。
        // 同时必须放在自动弹出设置开关之前：即使关闭点击弹板，点外部输入框切换前台后
        // 立即上屏仍可能出现前台未稳，竞态信号不能跟着开关一起被跳过。
        Services.TextCommitService.NotifyPointerClick(_lastClickPid);

        if (!_settings.AutoPopupOnEditText && !_settings.HideOnFocusLeave)
        {
            return;
        }

        if (e.IsTouch ? !_settings.AutoPopupOnTouchClick : !_settings.AutoPopupOnMouseClick)
        {
            return;
        }

        // 弹出与收起共用同一个点击信号判断：点到输入框就弹，点到非输入区就收。
        // 手写板已显示时：点外部输入框→按开关重新定位到新点击处（"一直跟随"）；
        // 点非输入区→收起；点自己的面板已在上面排除。
        if (_padVisible)
        {
            if (_settings.HideOnFocusLeave || _settings.ShowPadAtClickPosition)
            {
                HandleClickAwayFromText(e.X, e.Y);
            }
            return;
        }

        if (!_settings.AutoPopupOnEditText)
        {
            return;
        }

        // WM_LBUTTONDOWN 回调发生在目标程序处理点击之前：此刻焦点和插入符都还没更新。
        // Qt / Chromium（微信 / QQ）输入框完全不在 UIA 树里，唯一可靠的信号是插入符，
        // 而它刚打开时要等输入上下文初始化才出现。因此改为持续轮询一小段时间，
        // 一旦出现插入符就立即弹。generation 用来丢弃过期结果：
        // 用户已经点了别处、或面板已经弹出时，旧轮询立即停止，不会误弹。
        var x = e.X;
        var y = e.Y;
        var generation = ++_popupProbeGeneration;
        _ = Task.Run(async () =>
        {
            await Task.Delay(AutoPopupProbeDelay).ConfigureAwait(false);
            for (var i = 0; i < AutoPopupPollCount; i++)
            {
                if (generation != _popupProbeGeneration)
                {
                    return;
                }

                var hit = false;
                var verbose = i == 0 || i == AutoPopupPollCount - 1;
                var phase = i == 0 ? "首探" : (verbose ? "末探" : string.Empty);
                PostToUi(() => hit = TryAutoPopupByClick(x, y, phase, verbose));
                if (hit)
                {
                    return;
                }

                await Task.Delay(AutoPopupPollInterval).ConfigureAwait(false);
            }
        });
    }

    // 首探尽量贴近点击：UIA 树刷新通常几十毫秒内完成，20ms 首探能在用户感知前命中；
    // 间隔 30ms 让"首探落空→下一次命中"从原来的 80~700ms 缩短到一个 UIA 调用周期。
    // 轮询次数从 32 提到 72：微信 / QQ 的 Qt 插入符首次初始化要 1~2 秒，旧窗口只有
    // 约 1 秒，caret 出现时轮询已结束，用户要重复点击。延长到约 2.2 秒覆盖初始化；
    // Qt 路径每轮只剩便宜信号（FromPoint/子树/TSF 已跳过），高频轮询几乎零开销。
    private const int AutoPopupProbeDelay = 20;
    private const int AutoPopupPollInterval = 30;
    private const int AutoPopupPollCount = 72; // 约 20 + 72*30 ≈ 2.2 秒

    /// <summary>
    /// 手写板显示期间，用户点击了屏幕某处：若落在外部非输入区，视为「焦点离开文本框」并收起。
    /// 与弹出共用 IsClickOnInputTarget，保证两套行为基于完全相同的输入意图信号。
    /// 点自己的面板 / 设置窗口、点外部输入框都不收起。
    /// </summary>
    private void HandleClickAwayFromText(int x, int y)
    {
        var generation = ++_popupProbeGeneration;
        _ = Task.Run(async () =>
        {
            await Task.Delay(AutoPopupProbeDelay).ConfigureAwait(false);
            if (generation != _popupProbeGeneration)
            {
                return;
            }

            PostToUi(() =>
            {
                if (generation != _popupProbeGeneration || !_padVisible)
                {
                    return;
                }

                // 手指正按在面板内 / 刚成功上屏的静默期内，不做收起判断。
                // 触摸候选字时，全局钩子会把触点误判成“点击外部”，这里统一挡掉。
                if (ShouldSuppressHide())
                {
                    return;
                }

                try
                {
                    var hwnd = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = x, Y = y });
                    if (hwnd == IntPtr.Zero)
                    {
                        return;
                    }
                    NativeMethods.GetWindowThreadProcessId(hwnd, out var clickPid);
                    if (clickPid == NmCompat.ProcessId)
                    {
                        return; // 点自己的面板 / 设置，不收起。
                    }

                    var onInputTarget = IsClickOnInputTarget(x, y, "收起", "保持", true, forHide: true, out var reason);
                    if (onInputTarget)
                    {
                        // 点击外部输入框但面板保持显示时，ShowPad(captureTarget:false) 不会
                        // 重新捕获前台目标。若也等 250ms 的 _targetTracker 周期，快速点新
                        // 输入框后立刻上屏会打进旧窗口，因此这里立即刷新目标与焦点控件。
                        _commitService.CaptureForegroundWindow();

                        // "显示在点击位置"开关打开且点击在外部输入框：把手写板移动到新点击处，
                        // 实现多文式"一直跟随点击的输入框"；关闭时保留用户手动拖动的位置。
                        if (_settings.ShowPadAtClickPosition && clickPid != NmCompat.ProcessId)
                        {
                            ErrorLog.AppendLine($"点击保持：跟随到新输入框 ({x},{y}) pid={clickPid}（{reason}）");
                            ShowPad(captureTarget: false, positionNearCursor: false, followX: x, followY: y);
                        }
                        else
                        {
                            ErrorLog.AppendLine($"点击收起：仍在输入框，保持面板（{reason}）");
                        }
                        return;
                    }

                    ErrorLog.AppendLine($"点击收起：点到非输入区 pid={clickPid}，收起面板");
                    _watcherSawTextTarget = false;
                    _lastAutoPopupHandle = IntPtr.Zero;
                    HidePad();
                }
                catch (Exception ex)
                {
                    ErrorLog.AppendException("点击非输入区自动收起判断", ex);
                }
            });
        });
    }

    /// <summary>
    /// 由「检测到输入意图」统一弹出。无论命中哪一路信号（UIA 焦点 / caret / 点击坐标），
    /// 都必须打上「已进入输入框」标记，供「焦点离开自动收起」追踪。
    /// 弹出与收起共用这一个标记，避免两套信号源脱节导致弹出后不收起。
    /// </summary>
    private void ShowPadFromInputIntent(string reason, int clickX = -1, int clickY = -1)
    {
        ErrorLog.AppendLine(reason);
        _watcherSawTextTarget = true;
        // 记录本次输入意图的目标进程与点击坐标，供焦点 watcher 跨进程收起判断 /
        // 「显示在点击位置」重新定位使用。CaptureForegroundWindow 在 ShowPad 内调用，
        // 这里先按点击坐标取前台目标进程，取不到再用点击命中的窗口。
        _autoPopupTargetPid = _commitService.CurrentTarget.ProcessId;
        if (clickX >= 0 && clickY >= 0)
        {
            _autoPopupX = clickX;
            _autoPopupY = clickY;
            if (_autoPopupTargetPid == 0)
            {
                var hwnd = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = clickX, Y = clickY });
                NativeMethods.GetWindowThreadProcessId(hwnd, out _autoPopupTargetPid);
            }
        }

        ShowPad(captureTarget: true);
    }

    /// <summary>
    /// 判断点击是否落在可输入位置。多文式多重信号，任一命中即弹：
    /// 1) 焦点元素（AutomationElement.FocusedElement）—— Qt/Chromium 输入框唯一可靠暴露点；
    /// 2) 前台线程可见插入符 —— 标准编辑控件；
    /// 3) 点击坐标的 UIA 元素 —— 标准 Edit/Document/可写值。
    /// 每个信号都写入诊断日志，便于定位兼容性问题。
    /// </summary>
    private bool TryAutoPopupByClick(int x, int y, string phase, bool verbose = true)
    {
        if (!_settings.AutoPopupOnEditText || _padVisible)
        {
            return false;
        }

        var hit = IsClickOnInputTarget(x, y, phase, "弹出", verbose, forHide: false, out var reason);
        if (hit)
        {
            ShowPadFromInputIntent(reason, x, y);
        }
        return hit;
    }

    /// <summary>
    /// 纯判断：点击点 (x,y) 是否落在可输入目标上。弹出与收起共用这一套信号，
    /// 不产生任何副作用；命中信号描述通过 reason 返回，由调用方决定弹出或收起。
    /// </summary>
    private bool IsClickOnInputTarget(int x, int y, string phase, string action, bool verbose, bool forHide, out string reason)
    {
        reason = string.Empty;
        try
        {
            var point = new Point(x, y);

            // 自己的面板 / 设置窗口不触发。
            var hwnd = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = x, Y = y });
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            NativeMethods.GetWindowThreadProcessId(hwnd, out var clickPid);
            if (clickPid == NmCompat.ProcessId)
            {
                return false;
            }

            // 聊天 Qt 白名单（微信 / QQ）需提前算好：下面多处用它决定是否跳过昂贵的 UIA。
            var isChatQt = IsChatQtProcess((uint)clickPid);

            // 信号顺序按「快且准 → 慢且兜底」排列，避免昂贵的 UIA 子树遍历拖慢每次点击：
            //   WorkBuddy / Chromium 的 UIA 树有上百节点，完整遍历要 1 秒以上，
            //   但它其实靠下面的 FromPoint（坐标元素）就能命中。子树遍历只作为末探兜底。
            // 诊断变量先声明，末尾统一写日志。
            var focusedType = "null";
            var focusClass = "-";
            var focusDlgCode = -1;
            var caretHit = false;
            var pointType = "null";
            var chatCaretDiag = "-";
            var clickWindowClass = WindowInterop.GetWindowClass(hwnd);

            // 桌面 / 任务栏 / 菜单 / 文件列表明确不是输入区：这些窗口的
            // WM_GETDLGCODE 会返回 DLGC_WANTCHARS（ListView 的键入定位），
            // 且矩形覆盖整屏，是"点桌面图标也弹板"的直接元凶。必须在任何信号前排除。
            if (IsDefinitelyNonInputClass(clickWindowClass))
            {
                if (verbose)
                {
                    ErrorLog.AppendLine($"点击{action}[{phase}]排除：点击窗口 cls={clickWindowClass} pid={clickPid}");
                }
                return false;
            }

            // 快速通道：同一输入框里连续点击时直接命中。这里的矩形来自上一次 UIA
            // 真实命中的元素，比每帧重新反查快两个数量级，是 WorkBuddy「跟上多文」
            // 的关键。缓存条目按同进程 + 命中矩形判定，且 2 秒过期。
            if (IsCachedInputRegion((uint)clickPid, x, y))
            {
                reason = $"点击{action}[{phase}]：输入区域缓存命中 pid={clickPid}";
                return true;
            }

            // I-beam 光标即时通道（0.01ms）：借鉴多文「进程内即时感知」的外部等价物。
            // 鼠标停在可编辑文本上时系统把光标设成 I-beam，GetCursorInfo 一次 Win32
            // 调用即可读出，完全绕开 WorkBuddy 首次 1.2 秒的 FromPoint 冷查询——这是
            // 「首次点击慢几秒」的根治。实测区分度：WorkBuddy 输入框 IBEAM、展示区
            // ARROW/HAND、桌面图标 ARROW。只在 Chromium 系窗口启用，避免只读 PDF /
            // 文档正文（同样是 I-beam）在非 Chromium 程序里误弹。
            // 聊天 Qt（微信4.0 / QQ）：输入框是 Chromium contenteditable 内核，
            // 鼠标悬停时光标是 I-beam，消息列表 / 按钮上是箭头 / 手型——这是多文式
            // 即时感知在外部的等价物，0.01ms 且区分度高。微信4.0 用 Qt 外壳类名
            // （Qt51514QWindowIcon），IsChromiumWindowClass 认不出，故这里单列 isChatQt。
            if (_settings.AutoPopupOnMouseClick
                && (IsWorkBuddyWindow(hwnd) || isChatQt)
                && IsIBeamCursorAt(x, y))
            {
                // 记一个以点击点为中心的小矩形，供同一输入框后续点击走缓存；
                // 预热线程的 FromPoint 之后会用真实元素矩形刷新它。
                RememberInputRegion((uint)clickPid, clickWindowClass,
                    new Rect(x - 160, y - 32, 320, 64));
                reason = $"点击{action}[{phase}]：I-beam 光标快通道 cls={clickWindowClass} pid={clickPid}";
                return true;
            }

            // Chromium 判据必须同时看「点击点窗口」和「焦点窗口」的类名：
            // 同一输入框里不同位置点下去，WindowFromPoint 命中的子窗口类名不稳定
            // （Chrome_RenderWidgetHostHWND / 其它容器），只有焦点窗口 Chrome_WidgetWin_1
            // 恒定。曾因收起判断只看点击点类名，导致弹出认得出、再点却认不出而误收起。
            var focusWindowClass = "-";
            var focusInfo = new NativeMethods.GUITHREADINFO
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.GUITHREADINFO>(),
            };
            var hasFocusInfo = false;
            try
            {
                // 只取一次前台线程信息：原来这里和信号 3 各取一次，两次跨线程同步
                // 调用在 WorkBuddy 里能占到上百毫秒，合并后每次点击少一半 Win32 往返。
                hasFocusInfo = NativeMethods.GetGUIThreadInfo(0, ref focusInfo) && focusInfo.hwndFocus != IntPtr.Zero;
                if (hasFocusInfo)
                {
                    focusWindowClass = GetClassSafe(focusInfo.hwndFocus);
                }
            }
            catch (Exception)
            {
                hasFocusInfo = false; // 焦点窗口取不到时退回只看点击点类名，不影响其它信号。
            }

            if (IsDefinitelyNonInputClass(focusWindowClass))
            {
                if (verbose)
                {
                    ErrorLog.AppendLine($"点击{action}[{phase}]排除：焦点窗口 cls={focusWindowClass} pid={clickPid}");
                }
                return false;
            }

            var isChromium = IsChromiumWindowClass(clickWindowClass)
                             || IsChromiumWindowClass(focusWindowClass);

            // Qt 自绘窗口（微信 / QQ / 多文）：输入框在 UIA 树里只暴露成整窗 Window，
            // writable=False。现场日志反复证实：微信 FromPoint 永远返回
            // ControlType.Window / writable=False / rect=整窗，从没识别出输入框，
            // 却每次阻塞 131ms 以上（首次更久）——这正是"微信点了很久才弹"的直接原因。
            // 微信真正可靠的信号是插入符（见上方 IsChatCaretActive），无需 UIA。
            // 因此所有 Qt 一律跳过昂贵的 UIA / 子树 / TSF 查询，只走便宜的插入符信号。
            var isQt = IsQtWindowClass(clickWindowClass) || IsQtWindowClass(focusWindowClass);

            // 便宜信号快通道（0.02ms）：插入符命中就用它，绝不落到 737ms 的 FromPoint。
            // 微信 / QQ 的 Qt 自绘输入框在 UIA 里只暴露整窗，唯一可靠信号就是插入符；
            // 过去它排在 FromPoint 之后，被慢调用拖住，是"微信点了很久才弹"的直接原因。
            // 桌面误弹已由前置窗口类排除兜底，这里放宽不会重新引入。
            // 微信插入符矩形是 Qt 私有的 2x2 光标，位置可能离点击点数百像素（实测点击
            // (800,824) 时 hwndCaret 矩形在 (367,653,369,655)），用 HasForegroundCaret
            // 的 240px 邻近判断会永远落空；聊天 Qt 改用只看"前台进程是否有可见插入符"
            // 的宽松判据 IsChatCaretActive，它才是微信的真实弹板信号。
            // 注意：聊天 Qt 的宽松插入符对弹出和收起都生效。实测微信输入框获得焦点时
            // hwndCaret 可见、点击非输入区（工具栏按钮 / 消息气泡）时插入符消失，
            // 因此它同时是"仍在输入框"的准确判据。收起路径也用它，点第二个输入框
            // 才会跟随而不是被误收起；而点真正非输入区时插入符已消失，仍会正常收起。
            var chatCaretHit = isChatQt && IsChatCaretActive((uint)clickPid, out chatCaretDiag);
            if (_settings.AutoPopupOnCaret
                && (HasForegroundCaret((uint)clickPid, x, y) || chatCaretHit))
            {
                var caretSrc = chatCaretHit ? "聊天Qt宽松插入符" : "插入符邻近";
                reason = $"点击{action}[{phase}]：插入符快通道命中({caretSrc}) pid={clickPid}";
                return true;
            }

            // 信号 1：点击坐标处的 UIA 元素——最便宜且对 Chromium / 标准控件最准。
            // 放第一位，WorkBuddy / Edge 输入框在这里即刻命中，不再等子树遍历。
            //
            // 关键：弹出与收起必须共用这一信号。曾因收起判断(forHide)跳过 FromPoint，
            // 导致 WorkBuddy 输入框「弹得出来、再点却被判成非输入区而收起」——弹出靠
            // 这里的 Chromium 几何规则命中，收起却看不到，两套信号脱节就是抖动根因。
            // 命中元素仍需覆盖点击点，所以不会把点空白处误判成输入框。
            try
            {
                // Qt 自绘窗口的 FromPoint 只返回整窗，白白阻塞 131ms（首次更久），跳过。
                if (isQt)
                {
                    // 直接用 int 局部变量占位，保持末尾日志变量结构不变。
                    pointType = "Qt-自绘跳过";
                }
                var element = isQt ? null : AutomationElement.FromPoint(point);
                if (element is not null)
                {
                    // 一次 .Current 快照取全部属性：Chromium 的 UIA 属性每次访问都是
                    // 跨进程往返，重复读取 ControlType / Rectangle 是弹板慢的主因。
                    var info = element.Current;
                    var type = info.ControlType;
                    pointType = type?.ProgrammaticName ?? "?";
                    // 自绘输入框（微信 / QQ 的 Qt 控件）可能映射成任意 ControlType，
                    // 但只要带可写 ValuePattern 就是输入框。桌面误弹已由前置窗口类排除，
                    // 这里放宽不会重新引入 SysListView32 / DirectUIHWND 的误判。
                    if (info.ProcessId != NmCompat.ProcessId && IsTextEntryTarget(element, type))
                    {
                        RememberInputRegion((uint)clickPid, clickWindowClass, info.BoundingRectangle);
                        reason = $"点击{action}[{phase}]：坐标命中 {pointType} pid={clickPid}";
                        return true;
                    }
                    // WorkBuddy / Edge 的 contenteditable 输入框：Custom 扁条，标准信号认不出。
                    // 用几何启发式（父链扁条 + Chromium 内核）即刻命中，恢复到旧版的速度。
                    if (IsChromiumInlineEditor(element, info.ProcessId, info.BoundingRectangle,
                            info.ControlType, isChromium, x, y))
                    {
                        RememberInputRegion((uint)clickPid, clickWindowClass, info.BoundingRectangle);
                        reason = $"点击{action}[{phase}]：Chromium 输入框命中 {pointType} pid={clickPid}";
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                pointType = "err:" + ex.GetType().Name;
            }

            // 信号 2：点击后真正获得焦点的元素（弹出/收起共用，理由同信号 1）。
            // 关键约束：焦点元素必须真的覆盖点击坐标。UIA 的 FocusedElement 会滞后——
            // 点 explorer 空白处 / WorkBuddy 正文 / Edge 网页时，它仍指向旧的输入框或
            // Document，只看控件类型会把这些误判成输入框（用户反馈的"不是输入框也弹"）。
            // Chromium 的输入框已由信号 1 的坐标几何规则覆盖；FocusedElement 在
            // Chromium 上既慢又常停在只读 Document，直接跳过这次昂贵跨进程调用。
            if (!isChromium && !isQt)
            {
                try
                {
                    var focused = AutomationElement.FocusedElement;
                    if (focused is not null)
                    {
                        var info = focused.Current; // 同样一次快照，避免重复 .Current
                        var type = info.ControlType;
                        focusedType = type?.ProgrammaticName ?? "?";
                        if (info.ProcessId != NmCompat.ProcessId
                            && IsTextEntryTarget(focused, type)
                            && RectContainsPoint(info.BoundingRectangle, x, y))
                        {
                            reason = $"点击{action}[{phase}]：焦点命中 {focusedType} pid={clickPid}";
                            return true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    focusedType = "err:" + ex.GetType().Name;
                }
            }

            // 信号 3：前台焦点窗口本身可接收字符（Win32 层面，不依赖 UIA / 插入符）。
            // 微信刚启动时 UIA 树和插入符都要几分钟才建好，但焦点窗口的类 / DLGC 是即时的。
            var focusHwnd = hasFocusInfo ? focusInfo.hwndFocus : IntPtr.Zero;
            var focusHit = false;
            try
            {
                if (focusHwnd != IntPtr.Zero)
                {
                    focusClass = GetClassSafe(focusHwnd);
                    NativeMethods.GetWindowThreadProcessId(focusHwnd, out var focusPid);
                    // 焦点窗口必须覆盖点击坐标：否则同一进程里点了非输入区（按钮 / 列表 / 标题栏），
                    // 焦点仍停在输入框上，DLGC 会把这里误判成输入意图。
                    // 另外排除覆盖大半屏的容器窗口：这类窗口（桌面 / 资源管理器）的
                    // DLGC_WANTCHARS 只是"键入定位"，不是文本输入框。
                    if (focusPid == clickPid && WindowRectContainsPoint(focusHwnd, x, y)
                        && !WindowCoversMostOfScreen(focusHwnd))
                    {
                        var result = UIntPtr.Zero;
                        var ok = NativeMethods.SendMessageTimeout(
                            focusHwnd, NativeMethods.WmGetDlgCode, UIntPtr.Zero, IntPtr.Zero,
                            NativeMethods.SmtoAbortIfHung, 120, out result);
                        if (ok != IntPtr.Zero)
                        {
                            focusDlgCode = (int)result.ToUInt32();
                            focusHit = (focusDlgCode
                                        & (NativeMethods.DlgcWantChars
                                           | NativeMethods.DlgcHasSetSel
                                           | NativeMethods.DlgcWantAllKeys)) != 0;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                focusClass = "err:" + ex.GetType().Name;
            }

            if (focusHit)
            {
                reason = $"点击{action}[{phase}]：焦点窗口命中 cls={focusClass} dlg={focusDlgCode} pid={clickPid}";
                return true;
            }

            // 信号 4：前台可见插入符。Qt 自绘光标常不设 GUI_CARETBLINKING，
            // 因此只要有 hwndCaret 且属于点击进程就认，不再强制闪烁标志。
            // 但插入符必须在点击坐标附近——否则同进程其它输入框有插入符时会误弹。
            if (!chatCaretHit && isChatQt)
            {
                chatCaretHit = IsChatCaretActive(clickPid, out chatCaretDiag);
            }
            caretHit = _settings.AutoPopupOnCaret
                       && (HasForegroundCaret(clickPid, x, y) || chatCaretHit);
            if (caretHit)
            {
                reason = $"点击{action}[{phase}]：插入符命中 pid={clickPid}";
                return true;
            }

            // 信号 5（兜底，最慢）：焦点元素子树里藏的 Edit / 可写 ValuePattern。
            // Qt 程序（微信 / QQ）把输入框映射成 Window，只能靠这个信号。
            // Chromium（WorkBuddy / Edge）子树上百节点，即便有 250ms 时间预算，
            // 一次 .Current 调用仍可能卡住 UI 线程数秒（日志里出现过近 10 秒间隔），
            // 而它们的输入框已由信号 1 的 IsChromiumInlineEditor 覆盖。因此对 Chromium
            // 直接跳过整棵子树遍历——这是「点击输入框半天才弹板」的主要元凶。
            if (verbose && phase == "末探" && !isQt
                && !IsChromiumWindowClass(clickWindowClass)
                && !IsChromiumWindowClass(focusWindowClass))
            {
                string subtreeDesc;
                if (SearchEditableSubtree(SafeFocusedElement(), x, y, out subtreeDesc))
                {
                    reason = $"点击{action}[{phase}]：焦点子树命中 {subtreeDesc} pid={clickPid}";
                    return true;
                }
                if (subtreeDesc.Length > 0)
                {
                    ErrorLog.AppendLine($"点击{action}[{phase}]：焦点子树诊断 {subtreeDesc}");
                }
            }

            if (verbose)
            {
                // action/phase 不要拼反：收起判断的 action 是「保持」、phase 是「收起」，
                // 旧写法固定输出「点击弹出[收起]」会误导排查。
                ErrorLog.AppendLine(
                    $"点击{action}[{phase}]未命中：pid={clickPid} focused={focusedType} "
                    + $"focusCls={focusClass} dlg={focusDlgCode} caret={caretHit} point={pointType}"
                    + (isChatQt ? $" chatCaret={chatCaretDiag}" : string.Empty));
            }
            return false;
        }
        catch (Exception ex)
        {
            ErrorLog.AppendException("点击输入框自动弹出判断", ex);
            return false;
        }
    }

    private static AutomationElement? SafeFocusedElement()
    {
        try
        {
            return AutomationElement.FocusedElement;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 在元素子树中有限深度搜索可输入控件。Qt / Chromium 程序常把输入框映射为
    /// ControlType.Window，但子树里仍保留 Edit / 可写 ValuePattern。
    /// desc 同时用于诊断：记录遍历到的控件类型，便于确认某程序能否被识别。
    /// </summary>
    private static bool SearchEditableSubtree(AutomationElement? root, int x, int y, out string desc)
    {
        desc = string.Empty;
        if (root is null)
        {
            return false;
        }

        // 硬性时间预算：Chromium（WorkBuddy / Edge）的 UIA 树遍历单个节点的
        // .Current 调用就可能卡住几百毫秒，40 个节点实测能阻塞 UI 线程 8 秒——
        // 这正是「点击输入框半天没反应」的元凶。超时立即放弃，弹板交给更快的
        // FromPoint 信号；微信 / QQ 这类 Qt 程序树小、遍历快，仍在预算内正常工作。
        // 240ms 时微信（Qt）子树只遍历到 8 个节点就超时，还没走到真正的输入框，
        // 导致"微信不弹"。微信树小、单节点很快，放宽到 700ms 仍不会像 Chromium
        // 那样卡住数秒；Chromium 已在调用方整体跳过，不受影响。
        var deadline = Stopwatch.StartNew();
        const int TimeBudgetMs = 700;

        try
        {
            var walker = TreeWalker.ControlViewWalker;
            var seen = new List<string>();
            var queue = new Queue<(AutomationElement Element, int Depth)>();
            queue.Enqueue((root, 0));
            var visited = 0;

            while (queue.Count > 0 && visited < 90 && deadline.ElapsedMilliseconds < TimeBudgetMs)
            {
                var (element, depth) = queue.Dequeue();
                visited++;

                AutomationElement? child;
                try
                {
                    var type = element.Current.ControlType;
                    var name = element.Current.Name ?? string.Empty;
                    if (seen.Count < 12)
                    {
                        seen.Add($"{type.ProgrammaticName}:{name}");
                    }

                    // 命中元素必须真的覆盖点击点。否则焦点窗口里任意一个隐藏 / 别处的
                    // Edit（如工具栏搜索框）都会让整窗误判成输入框。
                    if (element.Current.ProcessId != NmCompat.ProcessId
                        && RectContainsPoint(element.Current.BoundingRectangle, x, y))
                    {
                        if (IsTextEntryTarget(element, type))
                        {
                            desc = type == ControlType.Edit
                                ? $"{type.ProgrammaticName}:{name}"
                                : $"ValuePattern:{name}";
                            return true;
                        }
                    }
                }
                catch (Exception)
                {
                    continue;
                }

                if (depth >= 8)
                {
                    continue;
                }

                try
                {
                    child = walker.GetFirstChild(element);
                    while (child is not null && deadline.ElapsedMilliseconds < TimeBudgetMs)
                    {
                        queue.Enqueue((child, depth + 1));
                        child = walker.GetNextSibling(child);
                    }
                }
                catch (Exception)
                {
                    // 子树遍历失败不影响其它信号。
                }
            }

            desc = string.Join(" | ", seen);
        }
        catch (Exception)
        {
            desc = string.Empty;
        }

        return false;
    }

    private static string GetClassSafe(IntPtr hwnd)
    {
        try
        {
            var sb = new System.Text.StringBuilder(128);
            return NativeMethods.GetClassName(hwnd, sb, sb.Capacity) > 0
                ? sb.ToString()
                : "-";
        }
        catch (Exception)
        {
            return "-";
        }
    }

    /// <summary>
    /// 前台线程是否显示插入符。用 idThread=0 取前台线程（微软文档推荐的跨进程方式），
    /// 要求插入符窗口属于点击进程且覆盖点击坐标——同一进程其它输入框有插入符时不能误弹。
    /// 不强制 GUI_CARETBLINKING：Qt / 自绘输入框常不设该标志。
    /// 优先用真实插入符矩形（带容差：点击瞬间 caret 可能停在文本中间而非点击处），
    /// 取不到时退回 hwndCaret 窗口矩形。
    /// </summary>
    private static bool HasForegroundCaret(uint clickPid, int x, int y)
    {
        var info = new NativeMethods.GUITHREADINFO
        {
            cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.GUITHREADINFO>(),
        };
        if (!NativeMethods.GetGUIThreadInfo(0, ref info) || info.hwndCaret == IntPtr.Zero)
        {
            return false;
        }

        if (NativeMethods.GetWindowThreadProcessId(info.hwndCaret, out var caretPid) == 0
            || caretPid != clickPid)
        {
            return false;
        }

        // 微信的输入框是 Qt 自绘，插入符矩形与实际点击点能差出 200px 以上；
        // 之前缩到 120px 导致微信完全识别不到输入意图。桌面图标误弹已由前置的
        // 窗口类排除（SysListView32 / DirectUIHWND）和 DLGC 整屏容器排除解决，
        // 不再需要靠缩小这个容差来挡，恢复 240px 以兼容 Qt。
        const int caretMargin = 240;
        var r = info.rcCaret;
        if (r.Right > r.Left && r.Bottom > r.Top
            && x >= r.Left - caretMargin && x <= r.Right + caretMargin
            && y >= r.Top - caretMargin && y <= r.Bottom + caretMargin)
        {
            return true;
        }

        // rcCaret 无效（自绘控件常不填）时退回插入符窗口矩形。
        return WindowRectContainsPoint(info.hwndCaret, x, y, 24);
    }

    /// <summary>
    /// 聊天类 Qt（微信 / QQ）专用插入符判据。这类自绘输入框的插入符是 Qt 私有绘制的
    /// 2x2 矩形，实测点击 (800,824) 时 hwndCaret 矩形却在 (367,653,369,655)，
    /// 与点击点差 400+px，套 HasForegroundCaret 的 240px 邻近判断会永远落空——这正是
    /// "微信点了不弹板"的根因。改为只看：前台线程存在可见插入符，且插入符窗口属于
    /// 点击进程，不再要求位置邻近。桌面 / 任务栏误弹已由前置窗口类排除兜底，
    /// 且调用方已限定 isChatQt 白名单进程，不会重新引入误判。
    /// </summary>
    private static bool IsChatCaretActive(uint clickPid, out string diag)
    {
        diag = string.Empty;
        if (clickPid == 0)
        {
            diag = "pid=0";
            return false;
        }

        try
        {
            var info = new NativeMethods.GUITHREADINFO
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.GUITHREADINFO>(),
            };
            if (!NativeMethods.GetGUIThreadInfo(0, ref info) || info.hwndCaret == IntPtr.Zero)
            {
                diag = "hwndCaret=0";
                return false;
            }

            if (NativeMethods.GetWindowThreadProcessId(info.hwndCaret, out var caretPid) == 0)
            {
                diag = "caretPid查询失败";
                return false;
            }

            // 微信4.0：点击命中的是 Weixin 外壳进程，但真实输入框由 WeChatAppEx
            // 子进程渲染，插入符窗口可能属于后者。因此除点击进程自身外，
            // 还接受与点击进程同属一个聊天应用的兄弟进程（进程名前缀匹配）。
            var hit = caretPid == clickPid || IsChatFamilyProcess(clickPid, caretPid);
            diag = $"caretPid={caretPid} clickPid={clickPid} hit={hit}";
            return hit;
        }
        catch (Exception ex)
        {
            diag = "err:" + ex.GetType().Name;
            return false;
        }
    }

    /// <summary>
    /// 两个进程是否属于同一个聊天应用家族（微信4.0 的 Weixin 外壳 + 多个 WeChatAppEx
    /// 渲染子进程；QQ 的 QQ + QQNT）。用于放宽插入符归属：允许插入符落在兄弟进程。
    /// </summary>
    private static bool IsChatFamilyProcess(uint pidA, uint pidB)
    {
        if (pidA == pidB)
        {
            return true;
        }

        try
        {
            using var a = System.Diagnostics.Process.GetProcessById((int)pidA);
            using var b = System.Diagnostics.Process.GetProcessById((int)pidB);
            var na = a.ProcessName;
            var nb = b.ProcessName;

            // 微信家族：Weixin / WeChat / WeChatAppEx / WeChatBrowser
            var wechat = new[] { "Weixin", "WeChat", "WeChatAppEx", "WeChatBrowser" };
            if (wechat.Contains(na, StringComparer.OrdinalIgnoreCase)
                && wechat.Contains(nb, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }

            // QQ 家族：QQ / QQNT
            var qq = new[] { "QQ", "QQNT" };
            return qq.Contains(na, StringComparer.OrdinalIgnoreCase)
                   && qq.Contains(nb, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>UIA 元素矩形是否覆盖屏幕坐标点（含容差，兼容 DIP / 物理像素与滞后布局）。</summary>
    private static bool RectContainsPoint(Rect rect, int x, int y, double margin = 6)
    {
        if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0)
        {
            return false;
        }

        return x >= rect.X - margin && x <= rect.X + rect.Width + margin
               && y >= rect.Y - margin && y <= rect.Y + rect.Height + margin;
    }

    /// <summary>Win32 窗口屏幕矩形是否覆盖坐标点（含容差）。</summary>
    private static bool WindowRectContainsPoint(IntPtr hwnd, int x, int y, int margin = 6)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
        {
            return false;
        }

        if (!NativeMethods.GetWindowRect(hwnd, out var rect))
        {
            return false;
        }

        return x >= rect.Left - margin && x <= rect.Right + margin
               && y >= rect.Top - margin && y <= rect.Bottom + margin;
    }

    /// <summary>元素是否暴露"可写"的 ValuePattern——Document 类型只有可写才算输入框。</summary>
    private static bool IsWritableValueElement(AutomationElement element)
    {
        return element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)
               && pattern is ValuePattern value
               && !value.Current.IsReadOnly;
    }

    /// <summary>按设置启停「点击文本框自动弹出 / 离开文本框自动收起」的焦点监听。</summary>
    private void UpdateFocusWatcher()
    {
        if (!_settings.AutoPopupOnEditText && !_settings.HideOnFocusLeave)
        {
            _focusWatcher?.Stop();
            return;
        }

        if (_focusWatcher is null)
        {
            _focusWatcher = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(400),
            };
            _focusWatcher.Tick += OnFocusWatcherTick;
        }

        _focusWatcher.Start();
    }

    private void OnFocusWatcherTick(object? sender, EventArgs e)
    {
        // 这个 timer 只负责「焦点触发弹出」以及「键盘切换焦点时的兜底收起」。
        // 鼠标点击引起的弹出 / 收起统一由点击钩子处理（IsClickOnInputTarget），
        // 避免两套信号源互相打架。
        //
        // 稳态快速通道：Win32 前台进程查询是微秒级，而 UIA FocusedElement + .Current
        // 是跨进程 COM 调用（实测轻目标 2.9ms、重目标可达 61ms，在 UI 线程执行）。
        // 以下两种状态下，无论 UIA 返回什么，后续分支都会直接 return，可安全跳过：
        //  1) 前台属于本进程；2) 面板已显示且前台仍是弹出时的目标进程。
        var foreground = WindowInterop.GetForegroundWindow();
        var foregroundPid = 0u;
        if (foreground != IntPtr.Zero)
        {
            NativeMethods.GetWindowThreadProcessId(foreground, out var pid);
            foregroundPid = pid;
        }

        if (foregroundPid == NmCompat.ProcessId
            || (_padVisible && _autoPopupTargetPid != 0 && foregroundPid == _autoPopupTargetPid))
        {
            return;
        }

        // 二次早退：焦点弹出关闭且没有面板需要兜底收起时，UIA 的结果对后续两个分支
        // 都不会产生影响。省掉每 400ms 一次跨进程 COM 调用（实测轻目标 3ms、重目标 70ms+），
        // 避免打字过程中 UI 线程被周期性阻塞。
        if (!_settings.AutoPopupOnFocus
            && (!_watcherSawTextTarget || !_settings.HideOnFocusLeave || !_padVisible))
        {
            return;
        }

        AutomationElement? focused = null;
        AutomationElement.AutomationElementInformation focusedInfo = default;
        var focusedPid = 0u;
        try
        {
            focused = AutomationElement.FocusedElement;
            if (focused is not null)
            {
                // Current 每次访问都是一次 COM 跨进程调用，取一次复用给后续字段。
                focusedInfo = focused.Current;
                focusedPid = (uint)focusedInfo.ProcessId;
            }
        }
        catch (Exception)
        {
            focused = null; // 部分控件不支持 UI Automation。
        }

        var isTextTarget = focused is not null && IsTextEntryTarget(focused);

        // —— 弹出分支（仅「识别焦点」开启时）——
        if (isTextTarget && focusedPid != NmCompat.ProcessId)
        {
            _watcherSawTextTarget = true;
            if (!_settings.AutoPopupOnEditText || !_settings.AutoPopupOnFocus || _padVisible)
            {
                return;
            }

            var handle = IntPtr.Zero;
            try
            {
                handle = new IntPtr(focusedInfo.NativeWindowHandle);
            }
            catch (Exception)
            {
                // 句柄不可用不影响其它判断。
            }

            if (handle != IntPtr.Zero && handle == _lastAutoPopupHandle)
            {
                return; // 同一个输入框，已弹过。
            }

            _lastAutoPopupHandle = handle;
            var desc = focusedInfo.ControlType?.ProgrammaticName ?? "Edit";
            ShowPadFromInputIntent($"焦点弹出：{desc} pid={focusedPid}");
            return;
        }

        // —— 收起兜底分支 ——
        // 收起一律交给点击钩子（HandleClickAwayFromText）基于实际点击坐标判断，
        // 不用这里的 FocusedElement 类型：Chromium / 微信等自绘输入框点击后
        // FocusedElement 会停在不可写的 Document / Window 上且没有系统 caret，
        // 用它判断"焦点已离开"会把刚弹出的面板在 400ms 后立刻误收（用户实测）。
        // 只有键盘 Tab 真正把焦点切到"另一个进程"时这里才兜底收起；同进程内
        // 焦点类型跳变（如 WorkBuddy 的 Edit→Document）一律不收。
        if (!_watcherSawTextTarget || !_settings.HideOnFocusLeave || !_padVisible)
        {
            return;
        }

        // 焦点仍在本进程（例如焦点跳回自己的面板 / 设置），不收。
        if (focusedPid == NmCompat.ProcessId)
        {
            return;
        }

        // 目标进程未知时绝不收起。手动弹板（悬浮球 / 托盘 / 热键）时前台可能是桌面，
        // CaptureForegroundWindow 会跳过 shell 窗口，CurrentTarget 仍是 None(pid=0)；
        // 此时焦点 watcher 看到焦点在 explorer(pid=4300) 会误判成"跨进程离开"，
        // 把刚弹出的面板在 400ms 内收掉——这就是"点悬浮球面板弹出立马关闭"的根因。
        // 没有有效目标进程就无从判断"离开"，收起统一交给点击钩子按实际点击坐标处理。
        if (_autoPopupTargetPid == 0)
        {
            return;
        }

        // 记录弹出时击中的目标进程；只有切到另一个进程才算真的离开。
        // _autoPopupTargetPid 由 ShowPadFromInputIntent 在弹出时写入。
        if (focusedPid == _autoPopupTargetPid)
        {
            return; // 还在弹出时的那个应用里（Chromium 焦点类型跳变很常见），保持。
        }

        if (HasAnyForegroundCaret())
        {
            return; // 前台还有插入符，视为仍在输入框。
        }

        // 手指正按在面板内 / 刚成功上屏的静默期内不收起：上屏会短暂改变焦点，
        // 这时的跨进程焦点跳变是注入副作用，不是用户真的离开输入框。
        if (ShouldSuppressHide())
        {
            return;
        }

        // 系统进程（csrss / ctfmon / dwm / ChsIME 等）不是用户的输入目标：
        // 上屏 / 输入法切换时 UIA 的 FocusedElement 会瞬间落到这些进程上，
        // 若据此判定“跨进程离开”就会把面板关掉（微信、WorkBuddy 均已实测）。
        // 这是通用规则，不针对具体软件；真正的离开由点击钩子按坐标判断。
        if (IsSystemProcess(focusedPid))
        {
            return;
        }

        _watcherSawTextTarget = false;
        _lastAutoPopupHandle = IntPtr.Zero;
        ErrorLog.AppendLine($"焦点离开收起(跨进程)：focused={(focused is null ? "null" : focused.Current.ControlType?.ProgrammaticName ?? "?")} pid={focusedPid} 弹出pid={_autoPopupTargetPid}");
        PostToUi(HidePad);
    }

    /// <summary>
    /// 是否为系统 / 输入法基础设施进程。这些进程没有用户可输入窗口，
    /// UIA 焦点落在它们是瞬态副作用，不能当作“用户切到别的应用”。
    /// </summary>
    private static bool IsSystemProcess(uint pid)
    {
        if (pid == 0)
        {
            return true;
        }

        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
            var name = proc.ProcessName;
            return name is "csrss" or "wininit" or "services" or "lsass" or "dwm"
                         or "ctfmon" or "ChsIME" or "SearchHost" or "sihost"
                         or "explorer" or "ShellExperienceHost" or "StartMenuExperienceHost"
                         or "RuntimeBroker" or "ApplicationFrameHost" or "TextInputHost";
        }
        catch (Exception)
        {
            return false; // 进程已退出 / 取不到，保持原有判断。
        }
    }

    /// <summary>前台线程是否存在任意可见插入符（不限定进程），用于收起前的二次确认。</summary>
    private static bool HasAnyForegroundCaret()
    {
        var info = new NativeMethods.GUITHREADINFO
        {
            cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.GUITHREADINFO>(),
        };
        return NativeMethods.GetGUIThreadInfo(0, ref info)
               && info.hwndCaret != IntPtr.Zero;
    }

    /// <summary>
    /// 判断元素是否是可输入文本的目标。只有三种可信信号：
    /// 1) Edit 控件（标准输入框）；
    /// 2) 可写 ValuePattern 的自定义输入框（Word / 浏览器输入框常映射到这里）；
    /// 3) Document 且有可写 ValuePattern（真正可编辑的文档正文）。
    /// 只读 Document（explorer 文件列表 / 网页正文 / WorkBuddy 展示区）与单纯的
    /// TextPattern（任何静态文本都有）一律不算——这两类是"不是输入框也弹"的主因。
    /// </summary>
    /// <summary>
    /// Chromium 系（WorkBuddy / Edge）单行输入框识别：这类 contenteditable 在 UIA 里
    /// 暴露成无 ValuePattern、focusable=False 的 Custom 扁条，控件类型还会随输入状态在
    /// Custom / Document / Text / Edit 间跳变，靠类型判断会时快时慢（收紧就慢、放松就误弹）。
    /// 稳定特征：FromPoint 或其 2~3 层父链里有一个覆盖点击点的"扁条"（高 18~72、宽 ≥ 80）。
    /// 正文 / 文件列表是大块 Document，不匹配这个几何特征，因此不会误弹。
    /// 只走有限父链、不做子树遍历，微秒级，不影响响应速度。
    /// </summary>
    /// <summary>命中过的位置加入短时缓存；只记真正覆盖点击点的矩形，且中心以点击点为准。</summary>
    private void RememberInputRegion(uint pid, string windowClass, Rect rect)
    {
        if (rect.IsEmpty || pid == 0 || rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        // 缓存矩形以命中的元素为准，但外扩 8px 覆盖 DPI / 滚动的微小偏差。
        var item = new InputRegionCache(pid, windowClass,
            (int)(rect.Left - 8), (int)(rect.Top - 8),
            (int)(rect.Right + 8), (int)(rect.Bottom + 8),
            NmCompat.TickCount64 + InputRegionTtlMs);

        lock (_inputRegions)
        {
            // 同一位置重复命中时刷新过期时间，而不是无限追加。
            for (var node = _inputRegions.First; node is not null; node = node.Next)
            {
                var old = node.Value;
                if (old.Pid == pid && old.WindowClass == windowClass
                    && Math.Abs(old.Left - item.Left) < 4 && Math.Abs(old.Top - item.Top) < 4)
                {
                    node.Value = item;
                    _inputRegions.Remove(node);
                    _inputRegions.AddLast(node);
                    return;
                }
            }

            _inputRegions.AddLast(item);
            while (_inputRegions.Count > InputRegionMax)
            {
                _inputRegions.RemoveFirst();
            }
        }
    }

    /// <summary>最近 2 秒内、同进程同窗口类、且落在已命中矩形内的点击直接算输入意图。</summary>
    private bool IsCachedInputRegion(uint pid, int x, int y)
    {
        if (!_settings.AutoPopupOnMouseClick && !_settings.AutoPopupOnTouchClick)
        {
            return false;
        }

        lock (_inputRegions)
        {
            var now = NmCompat.TickCount64;
            // LinkedListNode 被 Remove 后 Next 会置空，必须先保存后继再删除，
            // 否则链表头部出现过期项时整个遍历会提前中断，后续有效矩形被漏判。
            var node = _inputRegions.First;
            while (node is not null)
            {
                var next = node.Next;
                var r = node.Value;
                if (r.ExpiresAt <= now)
                {
                    _inputRegions.Remove(node);
                    node = next;
                    continue;
                }
                // 不强求窗口类完全一致：Chromium（WorkBuddy）同一输入框不同位置
                // 点击命中的子窗口类名会在 Chrome_WidgetWin_1 / Chrome_RenderWidgetHostHWND
                // 之间跳变，严格匹配会让预热缓存频繁落空。矩形本身已限定在真实输入框
                // 范围内，同进程 + 落在矩形内足以判定，且不会跨到桌面/列表等非输入区。
                if (r.Pid == pid
                    && x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom)
                {
                    return true;
                }

                node = next;
            }
        }
        return false;
    }

    /// <summary>
    /// 只把 I-beam 即时通道开放给 WorkBuddy 主窗口。Edge 网页正文、多文 DWMain
    /// 也是 Chrome_WidgetWin_1 类，但点只读网页 / 候选列表时光标同样是 I-beam，
    /// 不限定会重新引入误弹。WorkBuddy 顶层窗口标题恒为 "WorkBuddy"。
    /// </summary>
    private static bool IsWorkBuddyWindow(IntPtr hwnd)
    {
        try
        {
            // 顶层拥有者窗口的标题才是 "WorkBuddy"（点击点常落在渲染子窗口上）。
            var root = NativeMethods.GetAncestor(hwnd, 2 /* GA_ROOT */);
            if (root == IntPtr.Zero)
            {
                root = hwnd;
            }
            return WindowInterop.GetWindowTitle(root)
                .Contains("WorkBuddy", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 判断点击点处的系统光标是否为 I-beam（可编辑文本标志）。这是多文式即时感知
    /// 的外部等价物：一次 Win32 调用、约 0.01ms，比 UIA FromPoint 快两个数量级。
    /// 要求光标就停在点击点附近，避免"鼠标已移开、光标形状属于别处"的误判。
    /// </summary>
    private static bool IsIBeamCursorAt(int x, int y)
    {
        try
        {
            var ci = new NativeMethods.CURSORINFO
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.CURSORINFO>(),
            };
            if (!NativeMethods.GetCursorInfo(ref ci))
            {
                return false;
            }
            // 光标位置允许 24px 容差：钩子回调到判断之间有几十毫秒，鼠标可能有微小移动。
            if (Math.Abs(ci.ptScreenPos.X - x) > 24 || Math.Abs(ci.ptScreenPos.Y - y) > 24)
            {
                return false;
            }
            var ibeam = NativeMethods.LoadCursor(IntPtr.Zero, NativeMethods.IdcIBeam);
            return ibeam != IntPtr.Zero && ci.hCursor == ibeam;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>鼠标移动节流：只把"停留了一会儿"的位置交给预热线程，避免高频事件堆积。</summary>
    private void OnMouseMoved(object? sender, MouseMoveEventArgs e)
    {
        if (!_settings.AutoPopupOnEditText || !_settings.AutoPopupOnMouseClick)
        {
            return;
        }
        var now = NmCompat.TickCount64;
        if (now - Volatile.Read(ref _lastWarmupAt) < WarmupIntervalMs)
        {
            return;
        }
        Volatile.Write(ref _lastWarmupAt, now);
        _warmupQueue.Add((e.X, e.Y));
    }

    /// <summary>启动专用 STA 后台线程，异步做 FromPoint 命中并预热输入区域缓存。</summary>
    private void StartInputRegionWarmup()
    {
        if (_warmupThread is not null)
        {
            return;
        }
        _warmupThread = new Thread(() =>
        {
            // UIAutomation 的 FromPoint 在 STA 线程上调用（线程模型在下方 SetApartmentState 设置）。
            while (!_warmupQueue.IsCompleted)
            {
                // 自动弹出关闭时彻底静默：只排空队列，不做 FromPoint、不占 UIA / CPU。
                if (!_settings.AutoPopupOnEditText)
                {
                    while (_warmupQueue.TryTake(out _, 0))
                    {
                    }

                    _warmupQueue.TryTake(out _, 1000);
                    continue;
                }

                // 鼠标移动事件入队（120ms 节流，点击前的实时预热不受影响）；
                // 队列空时用低频心跳保底，覆盖「鼠标静止但焦点切换了输入框」。
                // 缓存 TTL 为 30 秒，1 秒心跳只会让 Chromium 上 380ms~1.2s 的
                // FromPoint 常驻占用 UIA 与 CPU，拖慢手写识别与面板绘制，故降到 3 秒。
                (int X, int Y) target;
                if (!_warmupQueue.TryTake(out var first, TimeSpan.FromMilliseconds(3000)))
                {
                    if (!NativeMethods.GetCursorPos(out var cur))
                    {
                        continue;
                    }
                    target = (X: cur.X, Y: cur.Y);
                }
                else
                {
                    target = (X: first.Item1, Y: first.Item2);
                }
                // FromPoint 在 Chromium 上可能耗时 1 秒，期间鼠标已移到别处。
                // 丢弃队列里积压的旧位置，只处理最新坐标，避免预热落后于鼠标。
                while (_warmupQueue.TryTake(out var newer))
                {
                    target = (X: newer.Item1, Y: newer.Item2);
                }
                try
                {
                    var hwnd = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = target.X, Y = target.Y });
                    if (hwnd == IntPtr.Zero)
                    {
                        continue;
                    }
                    NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
                    if (pid == 0 || pid == NmCompat.ProcessId
                        || IsDefinitelyNonInputClass(WindowInterop.GetWindowClass(hwnd)))
                    {
                        continue;
                    }

                    // 慢调用放在这里（不阻塞 UI）。取到元素后只缓存几何矩形。
                    var el = AutomationElement.FromPoint(new System.Windows.Point(target.X, target.Y));
                    if (el is null)
                    {
                        continue;
                    }
                    var info = el.Current;
                    var cls = WindowInterop.GetWindowClass(hwnd);
                    if (info.ProcessId != NmCompat.ProcessId && IsTextEntryTarget(el, info.ControlType))
                    {
                        RememberInputRegion((uint)pid, cls, info.BoundingRectangle);
                    }
                    else if (IsChromiumInlineEditor(el, info.ProcessId, info.BoundingRectangle,
                                 info.ControlType, IsChromiumWindowClass(cls), target.X, target.Y))
                    {
                        RememberInputRegion((uint)pid, cls, info.BoundingRectangle);
                    }
                }
                catch (Exception)
                {
                    // 预热失败无副作用，点击时仍走原有判断。
                }
            }
        })
        {
            IsBackground = true,
            Name = "LitheTouch-InputWarmup",
        };
        try { _warmupThread.SetApartmentState(System.Threading.ApartmentState.STA); } catch { }
        _warmupThread.Start();
    }

    /// <summary>
    /// 明确不可能承载文本输入的窗口类。桌面 / 资源管理器的 SysListView32、
    /// DirectUIHWND 会返回 DLGC_WANTCHARS（"键入定位"，不是输入文本），
    /// 且窗口矩形覆盖大半屏幕，是所有"点图标也弹板"误判的源头。
    /// </summary>
    private static bool IsDefinitelyNonInputClass(string cls)
    {
        if (string.IsNullOrEmpty(cls))
        {
            return false;
        }

        return cls is "Progman" or "WorkerW" or "SHELLDLL_DefView" or "SysListView32"
            or "SysTreeView32" or "DirectUIHWND" or "#32768" or "Shell_TrayWnd"
            or "tooltips_class32";
    }

    /// <summary>窗口是否覆盖主屏绝大部分区域（桌面 / 最大化容器），用于 DLGC 兜底排除。</summary>
    private static bool WindowCoversMostOfScreen(IntPtr hwnd)
    {
        if (!NativeMethods.GetWindowRect(hwnd, out var rect))
        {
            return false;
        }

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        // GetWindowRect 返回物理像素，必须用 GetSystemMetrics 取物理屏幕尺寸；
        // SystemParameters 是 DIP，在 125%/150% 缩放下会把大窗口误判成整屏容器。
        const int SM_CXSCREEN = 0;
        const int SM_CYSCREEN = 1;
        return width >= NativeMethods.GetSystemMetrics(SM_CXSCREEN) - 40
               && height >= NativeMethods.GetSystemMetrics(SM_CYSCREEN) - 120;
    }

    private static bool IsChromiumWindowClass(string windowClass)
    {
        return windowClass.Contains("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase)
            || windowClass.Contains("Chrome_RenderWidgetHost", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Qt 自绘窗口类（微信 / QQ / 多文主窗）：UIA 树里输入框不可见，只能靠插入符。</summary>
    private static bool IsQtWindowClass(string windowClass)
    {
        return windowClass.StartsWith("Qt", StringComparison.OrdinalIgnoreCase)
            || windowClass.Contains("Qt5", StringComparison.OrdinalIgnoreCase)
            || windowClass.Contains("Qt6", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 聊天类 Qt 程序（微信 / QQ）：这类窗口虽是 Qt 自绘，但其输入框能被 UIA 的
    /// FromPoint / FocusedElement 识别；过去和「多文」一样被 isQt 一刀切跳过，
    /// 导致 DLGC=0、caret=False 时六路信号全灭、微信完全不弹板。
    /// 这里按进程名精确放行，其它 Qt（DWMain/DWRegister 等多文进程）仍保留跳过。
    /// 进程名查询失败时返回 false（保守：维持原跳过行为，不改变未知程序）。
    /// </summary>
    private static bool IsChatQtProcess(uint pid)
    {
        if (pid == 0)
        {
            return false;
        }

        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
            var name = proc.ProcessName;
            return name is "Weixin" or "WeChat" or "QQ" or "QQNT";
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsChromiumInlineEditor(
        AutomationElement fromPoint, int processId, Rect rect, ControlType type,
        bool isChromium, int x, int y)
    {
        // 限定 Chromium 系内核，避免对 explorer / Java AWT / Qt 误用这个几何规则。
        // 两个类名任一命中即可：点击点窗口在输入框不同位置会变（渲染子进程 /
        // 容器窗口），而焦点窗口 Chrome_WidgetWin_1 恒定，是更可靠的兜底判据。
        if (!isChromium || processId == NmCompat.ProcessId)
        {
            return false;
        }

        try
        {
            var current = fromPoint;
            var currentRect = rect;
            var currentType = type;
            for (var depth = 0; depth <= 3 && current is not null; depth++)
            {
                rect = currentRect;
                type = currentType;
                var covers = RectContainsPoint(rect, x, y);
                // 扁条几何：WorkBuddy 多行输入框的 UIA 高度实测能超过 120，
                // 旧上限 120 会让首探落空、要等 UIA 刷新（约 700ms）才命中。
                // 放宽到 12~200、宽度 ≥40。曾加过「宽 ≥ 高×2.5」想排除按钮，
                // 结果 WorkBuddy 输入框宽度不够反而首探落空、明显变慢，故去掉；
                // 按钮 / 图标不会带可写 ValuePattern，由 IsTextEntryTarget 挡住。
                var isStrip = rect.Height >= 12 && rect.Height <= 200 && rect.Width >= 40;
                if (covers && isStrip
                    && (type == ControlType.Custom || type == ControlType.Edit
                        || type == ControlType.Text || type == ControlType.Group))
                {
                    return true;
                }

                current = TreeWalker.ControlViewWalker.GetParent(current);
                if (current is not null)
                {
                    var ancestor = current.Current; // 每层只取一次快照
                    currentRect = ancestor.BoundingRectangle;
                    currentType = ancestor.ControlType;
                }
            }
        }
        catch (Exception)
        {
            // 父链遍历失败不影响其它信号。
        }
        return false;
    }

    private static bool IsTextEntryTarget(AutomationElement element)
    {
        try
        {
            return IsTextEntryTarget(element, element.Current.ControlType);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 是否是可输入目标。Edit 直接算；其它控件（含 Qt / Chromium 自绘输入框）
    /// 以「可写 ValuePattern」为准。只读文档 / 列表项不带可写 ValuePattern，不会命中；
    /// 桌面 / 资源管理器的窗口类已在前置步骤排除，因此这里放宽不会造成误弹。
    /// </summary>
    private static bool IsTextEntryTarget(AutomationElement element, ControlType? type)
    {
        try
        {
            if (type == ControlType.Edit)
            {
                return true;
            }

            // 明确不可输入的控件直接排除，避免按钮 / 菜单项带 ValuePattern 时误判。
            if (type == ControlType.Button || type == ControlType.MenuItem
                || type == ControlType.TabItem || type == ControlType.ListItem
                || type == ControlType.TreeItem || type == ControlType.HeaderItem
                || type == ControlType.CheckBox || type == ControlType.RadioButton
                || type == ControlType.ComboBox || type == ControlType.Slider
                || type == ControlType.ScrollBar || type == ControlType.ProgressBar)
            {
                return false;
            }

            return IsWritableValueElement(element);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 钩子回调里的同步判断：只做纯计算，绝不触发识别 / 上屏 / UI 操作。
    /// 返回 true 的按键才会被吞掉，其余一律交还给目标窗口。
    /// </summary>
    private bool ShouldSwallowKey(KeyboardHookEventArgs e)
    {
        if (!e.IsKeyDown || !_padVisible)
        {
            return false;
        }

        var state = _padViewModel.GetHookState(_settings.HookMode, padVisible: true);
        return KeyboardHookPolicy.Decide(state, e.VirtualKey, e.Control, e.Alt, e.Win) == KeyDisposition.Intercept;
    }

    /// <summary>被拦截按键的业务处理：已在 UI 线程，可以安全访问 ViewModel。</summary>
    private void OnKeyboardHookKey(object? sender, KeyboardHookEventArgs e)
    {
        if (e.IsKeyDown)
        {
            NotifyBallActivity();
        }

        if (!e.IsKeyDown || !_padVisible)
        {
            return;
        }

        _padViewModel.HandleKey(e.VirtualKey, e.Control, e.Shift, e.CapsLock);
    }

    private void CreateFloatingBall()
    {
        var ball = new FloatingBallWindow();
        ball.OpenPadRequested += (_, _) => TogglePad(captureTarget: true);
        ball.SettingsRequested += (_, _) => OpenSettings();
        ball.ExitRequested += (_, _) => ExitApplication();
        ball.AutoPopupOnEditTextChanged += (_, enabled) => SetAutoPopupOnEditText(enabled);
        ball.HideOnFocusLeaveChanged += (_, enabled) => SetHideOnFocusLeave(enabled);
        ball.AutoPopupOnEditTextProvider = () => _settings.AutoPopupOnEditText;
        ball.HideOnFocusLeaveProvider = () => _settings.HideOnFocusLeave;
        ball.Moved += OnBallMoved;
        ball.SetIconTone(_settings.IconTone);
        ball.ApplyAppearance(_settings.LockFloatingBall, _settings.FloatingBallOpacity, _settings.FloatingBallScale,
            _settings.FloatingBallShape, _settings.FloatingBallIcon);
        _ball = ball;

        // 悬浮球常驻显示；不再提供"隐藏悬浮球"开关，临时隐藏交给托盘「闲时隐藏」。
        ShowFloatingBall();
    }

    private void SetAutoPopupOnEditText(bool enabled)
    {
        if (_settings.AutoPopupOnEditText == enabled)
        {
            return;
        }

        _settings.AutoPopupOnEditText = enabled;
        _settingsService.Save(_settings);
        UpdateKeyboardHook();
        UpdateFocusWatcher();
        if (enabled)
        {
            StartInputRegionWarmup();
        }
    }

    private void SetHideOnFocusLeave(bool enabled)
    {
        if (_settings.HideOnFocusLeave == enabled)
        {
            return;
        }

        _settings.HideOnFocusLeave = enabled;
        _settingsService.Save(_settings);
        UpdateFocusWatcher();
    }

    private void ShowFloatingBall()
    {
        if (_ball is null)
        {
            return;
        }

        try
        {
            _ball.ShowAt(RestoreBallPosition());
        }
        catch (Exception ex)
        {
            // 位置还原失败不应该让悬浮球消失：退到主屏默认位置再试一次。
            CrashHandler.Report("悬浮球显示失败", ex, showWindow: false);
            try
            {
                _ball.ShowAt(DefaultBallPosition());
            }
            catch (Exception fallbackError)
            {
                CrashHandler.Report("悬浮球默认位置显示失败，已隐藏悬浮球", fallbackError, showWindow: false);
                _startupWarnings.Add("悬浮球显示失败，已隐藏（可用托盘菜单重新打开）");
            }
        }
    }

    /// <summary>还原位置；跨 DPI 换算失败时回落到主屏右侧居中。</summary>
    private FloatingBallPosition RestoreBallPosition()
    {
        if (_ball is null)
        {
            return DefaultBallPosition();
        }

        try
        {
            return _ball.RestorePosition(_settings);
        }
        catch (Exception ex)
        {
            CrashHandler.Report("悬浮球位置还原失败", ex, showWindow: false);
            return DefaultBallPosition();
        }
    }

    private static FloatingBallPosition DefaultBallPosition()
    {
        var workArea = SystemParameters.WorkArea;
        return FloatingBallPlacement.DefaultPosition(
            FloatingBallWindow.BallSize,
            new RectD(workArea.X, workArea.Y, workArea.Width, workArea.Height));
    }

    /// <summary>
    /// 悬浮球常驻显示：设置变更 / 闲置隐藏恢复时调用。
    /// 不再提供手动隐藏开关，临时隐藏只由托盘「闲时隐藏」按计时处理。
    /// </summary>
    private void EnsureBallVisible()
    {
        _ballHiddenByIdle = false;
        ShowFloatingBall();
    }

    /// <summary>托盘「闲时隐藏」：勾选后计时隐藏悬浮球，输入意图会让它自动回来。</summary>
    private void ToggleIdleHideFromTray()
    {
        _settings.IdleHideFloatingBall = !_settings.IdleHideFloatingBall;
        _settingsService.Save(_settings);
        _tray?.SetIdleHideEnabled(_settings.IdleHideFloatingBall);
        ConfigureBallIdleTimer();
        if (_settings.IdleHideFloatingBall)
        {
            NotifyBallActivity();
        }

        _tray?.ShowStatus(_settings.IdleHideFloatingBall
            ? $"闲时隐藏：已开启，闲置 {BallIdleHideSeconds} 秒后自动隐藏悬浮球"
            : "闲时隐藏：已关闭");
    }

    /// <summary>按设置启停闲置计时；关闭时立刻把因闲置隐藏的球恢复。</summary>
    private void ConfigureBallIdleTimer()
    {
        if (!_settings.IdleHideFloatingBall)
        {
            _ballIdleTimer?.Stop();
            RestoreBallHiddenByIdle();
            return;
        }

        _ballIdleTimer ??= new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(BallIdleHideSeconds),
        };
        _ballIdleTimer.Tick -= OnBallIdleTimerTick;
        _ballIdleTimer.Tick += OnBallIdleTimerTick;
        _ballIdleTimer.Stop();
        _ballIdleTimer.Start();
    }

    /// <summary>收到输入活动：复位计时；若球已被闲置隐藏则先恢复显示。</summary>
    private void NotifyBallActivity()
    {
        if (!_settings.IdleHideFloatingBall)
        {
            return;
        }

        RestoreBallHiddenByIdle();
        _ballIdleTimer?.Stop();
        _ballIdleTimer?.Start();
    }

    private void RestoreBallHiddenByIdle()
    {
        if (!_ballHiddenByIdle)
        {
            return;
        }

        EnsureBallVisible();
    }

    private void OnBallIdleTimerTick(object? sender, EventArgs e)
    {
        if (!_settings.IdleHideFloatingBall || _ballHiddenByIdle)
        {
            return;
        }

        // 手写板或设置窗口可见时视为正在使用，不隐藏；顺手把计时复位。
        if (_padVisible || _settingsWindow?.IsVisible == true)
        {
            NotifyBallActivity();
            return;
        }

        _ballHiddenByIdle = true;
        try
        {
            _ball?.Hide();
        }
        catch (Exception ex)
        {
            _ballHiddenByIdle = false;
            CrashHandler.Report("闲时隐藏悬浮球失败", ex, showWindow: false);
        }
    }

    private void OnBallMoved(object? sender, FloatingBallMovedEventArgs e)
    {
        _settings.FloatingBallLeft = e.Left;
        _settings.FloatingBallTop = e.Top;
        _settings.FloatingBallEdge = e.Edge;
        _settings.FloatingBallPhysicalX = e.PhysicalX;
        _settings.FloatingBallPhysicalY = e.PhysicalY;
        _settingsService.Save(_settings);
    }

    private void OpenSettings()
    {
        // 已打开则活化已有窗口，避免重复开多个；设置与写字板都在顶层组内。
        if (_settingsWindow is not null)
        {
            try
            {
                if (_pad is not null)
                {
                    _pad.SuppressTopmost = true;
                }
                RaiseSettingsAbovePad(_settingsWindow);
                _settingsWindow.Activate();
            }
            catch { /* 窗口正在关闭，忽略 */ }
            return;
        }

        try
        {
            // 写字板保持显示，用户可边改边预览；先深拷贝一份作为取消时的回滚基线。
            _settingsBeforePreview = _settings.Clone();
            var viewModel = new SettingsViewModel(_settings, _userDictionary, _englishDictionary, _licenseService);
            var window = new SettingsWindow(viewModel)
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                // 设置打开期间与手写板同处顶层组；其它普通程序无法盖住手写板。
                // 关闭时窗口销毁，Topmost 不会残留。
                Topmost = true,
            };
            _settingsWindow = window;

            viewModel.PreviewRequested += (_, preview) => ApplyVisualPreview(preview);
            viewModel.KeyboardStylePreviewRequested += (_, _) =>
            {
                // 选择键盘风格 / 图标配色：显示手写板并切到 26 键，实时预览键帽效果。
                // 保持面板当前位置：预览只换外观，不跟随光标重新定位、不改动用户拖好的位置。
                ShowPad(captureTarget: false, positionNearCursor: false);
                _padViewModel.EnterKeyboardStylePreview();
            };
            viewModel.LicenseChanged += (_, activated) =>
            {
                // 授权成功后立刻移除面板水印，无需重启。
                _padViewModel.IsActivated = activated;
            };
            window.Closed += OnSettingsWindowClosed;
            window.Show();

            // 写字板保持 Topmost，设置也置顶并排到它上面；
            // 这样其它程序仍在两者下方，只有设置能盖住手写板。
            if (_pad is not null)
            {
                _pad.SuppressTopmost = true;
            }
            RaiseSettingsAbovePad(window);
            window.Activate();
        }
        catch (Exception ex)
        {
            _settingsWindow = null;
            // 设置窗口加载失败不应终止输入法；详细堆栈进 error.log，同时弹详情窗。
            CrashHandler.Report("打开设置窗口失败", ex, showWindow: true);
        }
    }

    /// <summary>
    /// 把设置窗口放到顶层组的最上方：写字板仍是 Topmost，其它程序继续在两者下方。
    /// 只调整 z 序，不改变窗口尺寸 / 焦点。
    /// </summary>
    private void RaiseSettingsAbovePad(SettingsWindow settings)
    {
        try
        {
            var handle = WindowInterop.GetHandle(settings);
            if (handle == IntPtr.Zero || !NativeMethods.IsWindow(handle))
            {
                return;
            }

            const uint flags = NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate;
            NativeMethods.SetWindowPos(handle, NativeMethods.HwndTopmost, 0, 0, 0, 0, flags);
        }
        catch
        {
            // 层级调整失败不影响窗口本身功能：设置窗口已 Activate，多数情况下仍在上面。
        }
    }

    /// <summary>
    /// 设置打开期间点击写字板：在顶层组内把写字板移到设置窗口之上。
    /// 其它普通程序仍在两者下方；再次点击设置窗口会换回来。
    /// </summary>
    public void BringPadAboveSettings(HandwritingPadWindow pad)
    {
        var settings = _settingsWindow;
        if (settings is null || !settings.IsVisible || !pad.IsVisible)
        {
            return;
        }

        try
        {
            var padHandle = WindowInterop.GetHandle(pad);
            if (padHandle == IntPtr.Zero)
            {
                return;
            }

            // 写字板本来就是 Topmost；HWND_TOPMOST 只调整顶层组内部顺序，
            // 让它盖住设置窗口，同时继续压住其它程序。
            const uint flags = NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate;
            NativeMethods.SetWindowPos(padHandle, NativeMethods.HwndTopmost, 0, 0, 0, 0, flags);
        }
        catch
        {
            // 层级互换失败不影响点击本身的输入行为。
        }
    }

    /// <summary>设置窗口被点击 / 激活时移到写字板之上，完成两者互换首层。</summary>
    public void BringSettingsAbovePad(SettingsWindow settings)
    {
        if (!ReferenceEquals(settings, _settingsWindow))
        {
            return;
        }

        try
        {
            var settingsHandle = WindowInterop.GetHandle(settings);
            if (settingsHandle == IntPtr.Zero)
            {
                return;
            }

            const uint flags = NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate;
            NativeMethods.SetWindowPos(settingsHandle, NativeMethods.HwndTopmost, 0, 0, 0, 0, flags);
        }
        catch
        {
            // 层级互换失败不影响设置窗口自身操作。
        }
    }

    /// <summary>设置窗口关闭后恢复写字板置顶，维持输入法面板始终可见的前提。</summary>
    private void RestorePadTopmost()
    {
        var pad = _pad;
        if (pad is null || !pad.IsVisible)
        {
            return;
        }

        try
        {
            WindowInterop.BringToTopWithoutActivation(pad);
        }
        catch
        {
            // 忽略：写字板下次 ShowPad 时仍会重新置顶。
        }
    }

    /// <summary>
    /// 设置窗口关闭：保存则提交全部设置（含热键/钩子/落盘），取消则回滚预览期间的视觉改动。
    /// </summary>
    private void OnSettingsWindowClosed(object? sender, EventArgs e)
    {
        var window = _settingsWindow;
        _settingsWindow = null;
        if (window is not null)
        {
            window.Closed -= OnSettingsWindowClosed;
        }

        var baseline = _settingsBeforePreview;
        _settingsBeforePreview = null;

        // 关闭设置后写字板重新置顶（打开期间被临时降级）。
        if (_pad is not null)
        {
            _pad.SuppressTopmost = false;
        }
        RestorePadTopmost();

        try
        {
            if (window?.Result is { } saved)
            {
                // 保存：走完整链路（落盘 + 热键 / 钩子 / 托盘 / 视觉）。
                ApplySettings(saved);
            }
            else if (baseline is not null)
            {
                // 取消 / 关闭：把预览期间原地改动的 _settings 恢复，并重新应用视觉。
                _settings = baseline;
                ApplyVisualPreview(baseline);
            }
        }
        catch (Exception ex)
        {
            ErrorLog.AppendException("设置窗口关闭处理失败", ex);
        }
        finally
        {
            // 还原键盘风格 / 配色预览期间临时切换的输入模式与布局。
            _padViewModel.ExitKeyboardStylePreview();
        }
    }

    /// <summary>
    /// 实时预览：把编辑中的视觉设置原地写回 _settings（accessor 读取同一引用），
    /// 只刷新主题 / 强调色 / 皮肤 / 面板尺寸与键帽布局，不重建引擎、不重注册热键钩子。
    /// </summary>
    private void ApplyVisualPreview(AppSettings preview)
    {
        var next = preview.Normalize();

        // 记录变更前的外观字段：只对真正变化的项做重活。
        // 拖动面板宽高滑块时每个刻度都会走到这里，若每次都重载主题/皮肤字典并刷新
        // 悬浮球与托盘，整个设置窗口和手写板会随刻度反复重排重绘，滑块明显不跟手。
        var themeChanged = _settings.Theme != next.Theme;
        var keyStyleChanged = _settings.KeyStyle != next.KeyStyle;
        var toneChanged = _settings.IconTone != next.IconTone;
        var ballChanged = _settings.LockFloatingBall != next.LockFloatingBall
            || Math.Abs(_settings.FloatingBallOpacity - next.FloatingBallOpacity) > 0.001
            || Math.Abs(_settings.FloatingBallScale - next.FloatingBallScale) > 0.001
            || _settings.FloatingBallShape != next.FloatingBallShape
            || _settings.FloatingBallIcon != next.FloatingBallIcon;
        var trayIconChanged = _settings.ShowTrayIcon != next.ShowTrayIcon
            || _settings.FloatingBallIcon != next.FloatingBallIcon;

        // 原地更新字段（不替换 _settings 引用，保证 PadViewModel 的 accessor 读到新值）。
        _settings.Theme = next.Theme;
        _settings.IconTone = next.IconTone;
        _settings.KeyStyle = next.KeyStyle;
        _settings.PadWidth = next.PadWidth;
        _settings.PadHeight = next.PadHeight;
        _settings.KeyboardKeySize = next.KeyboardKeySize;
        _settings.PinyinKeyboardLayout = next.PinyinKeyboardLayout;
        _settings.ShowModeBar = next.ShowModeBar;
        _settings.CandidateCount = next.CandidateCount;
        _settings.IdleHideFloatingBall = next.IdleHideFloatingBall;
        _settings.LockFloatingBall = next.LockFloatingBall;
        _settings.FloatingBallOpacity = next.FloatingBallOpacity;
        _settings.FloatingBallScale = next.FloatingBallScale;
        _settings.FloatingBallShape = next.FloatingBallShape;
        _settings.ShowTrayIcon = next.ShowTrayIcon;

        // 先确定按键皮肤，再解析「自动」主题，保证主题与键帽配色协调。
        if (keyStyleChanged)
        {
            ApplyKeyStyle(_settings.KeyStyle);
        }

        if (themeChanged || keyStyleChanged)
        {
            ThemeService.Apply(_settings.Theme, _settings.KeyStyle);
        }

        if (toneChanged)
        {
            AccentColorService.Apply(_settings.IconTone);
            _ball?.SetIconTone(_settings.IconTone);
            _tray?.SetIconTone(_settings.IconTone);
        }

        // 面板尺寸走 ResizePanel（带 clamp + 布局刷新），其余视觉字段交给轻量刷新。
        _padViewModel.ApplyVisualPreview(_settings);
        if (ballChanged)
        {
            _ball?.ApplyAppearance(_settings.LockFloatingBall, _settings.FloatingBallOpacity, _settings.FloatingBallScale,
                _settings.FloatingBallShape, _settings.FloatingBallIcon);
        }

        if (trayIconChanged)
        {
            _tray?.SetIconStyle(_settings.FloatingBallIcon);
            _tray?.SetTrayVisible(_settings.ShowTrayIcon);
        }
    }

    private void ApplySettings(AppSettings settings)
    {
        var previousHotkey = _settings.Hotkey;
        var previousModeHotkey = _settings.ModeSwitchHotkey;
        var previousRecognizer = _settings.Recognizer;
        var previousSpeechBackend = _settings.SpeechBackend;
        var previousWhisperPath = _settings.WhisperModelPath;

        _settings = settings.Normalize();

        if (!_settingsService.Save(_settings))
        {
            _padViewModel.SetStatus("设置已生效，但写入 settings.json 失败（可能没有写权限）");
        }

        // 开机启动开关同步到注册表 Run 项。
        AutoStartService.Apply(_settings.AutoStart);

        // 先确定按键皮肤，再解析「自动」主题，保证主题与键帽配色协调。
        ApplyKeyStyle(_settings.KeyStyle);
        if (!ThemeService.Apply(_settings.Theme, _settings.KeyStyle))
        {
            _padViewModel.SetStatus("主题资源加载失败，已沿用默认主题（详见 error.log）");
        }

        AccentColorService.Apply(_settings.IconTone);

        // 保存设置时不重置用户当前输入模式；默认输入方式只在软件启动时应用。
        _padViewModel.ApplySettings(_settings, applyDefaultInputMode: false);
        _tray?.UpdateHotkeyText(_settings.Hotkey);
        // 图标配色：悬浮球与托盘按同一个 tone 同步切换。
        _ball?.SetIconTone(_settings.IconTone);
        _ball?.ApplyAppearance(_settings.LockFloatingBall, _settings.FloatingBallOpacity, _settings.FloatingBallScale,
            _settings.FloatingBallShape, _settings.FloatingBallIcon);
        _tray?.SetIconTone(_settings.IconTone);
        _tray?.SetIconStyle(_settings.FloatingBallIcon);
        _tray?.SetTrayVisible(_settings.ShowTrayIcon);
        UpdateKeyboardHook();
        UpdateFocusWatcher();
        if (_settings.AutoPopupOnEditText)
        {
            StartInputRegionWarmup();
        }

        _tray?.SetIdleHideEnabled(_settings.IdleHideFloatingBall);
        ConfigureBallIdleTimer();

        if (!string.Equals(previousHotkey, _settings.Hotkey, StringComparison.OrdinalIgnoreCase))
        {
            var registration = _hotkey?.Register(HotkeyParser.Parse(_settings.Hotkey));
            if (registration is { Success: false })
            {
                MessageBox.Show(
                    registration.Value.Message,
                    "热键注册失败",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        if (!string.Equals(previousModeHotkey, _settings.ModeSwitchHotkey, StringComparison.OrdinalIgnoreCase))
        {
            var registration = _modeHotkey?.Register(HotkeyParser.Parse(_settings.ModeSwitchHotkey));
            if (registration is { Success: false })
            {
                MessageBox.Show(
                    registration.Value.Message,
                    "模式切换热键注册失败",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        if (previousRecognizer != _settings.Recognizer)
        {
            if (!TryStartupStep("切换识别后端", () =>
                {
                    var recognizer = RecognizerFactory.Create(_settings.Recognizer);
                    _recognizer = recognizer;
                    _padViewModel.UpdateRecognizer(recognizer);
                }))
            {
                // 切换失败保留原识别器，手写仍然可用。
                _padViewModel.SetStatus("识别后端切换失败，已保留原后端（详见 error.log）");
            }

            _ = CheckRecognizerAsync();
        }

        if (previousSpeechBackend != _settings.SpeechBackend
            || !string.Equals(previousWhisperPath, _settings.WhisperModelPath, StringComparison.Ordinal))
        {
            _speechController?.Dispose();
            var switched = TryStartupStep("切换语音后端", () =>
            {
                _speechController = CreateSpeechController();
                _padViewModel.UpdateSpeech(_speechController);
            });

            if (!switched)
            {
                _speechController = null;
                _padViewModel.UpdateSpeech(null);
                _padViewModel.SetSpeechAvailability("语音后端初始化失败，已停用语音输入（详见 error.log）", false);
            }

            _ = CheckSpeechAsync();
        }
    }

    private SpeechInputController CreateSpeechController()
    {
        var recognizer = SpeechRecognizerFactory.Create(_settings.SpeechBackend, _settings.WhisperModelPath);
        return new SpeechInputController(() => _settings, recognizer, dispatcher: Dispatcher);
    }

    private async Task CheckSpeechAsync()
    {
        if (_speechController is null)
        {
            _padViewModel.SetSpeechAvailability("语音后端未启用（初始化失败，详见 error.log）", false);
            return;
        }

        try
        {
            var availability = await _speechController.CheckAvailabilityAsync();
            _padViewModel.SetSpeechAvailability(availability.Message, availability.IsAvailable);
        }
        catch (Exception ex)
        {
            CrashHandler.Report("检查语音后端失败", ex, showWindow: false);
            _padViewModel.SetSpeechAvailability($"检查语音后端失败：{ex.Message}", false);
        }
    }

    private bool _forcedUpdateRunning;

    /// <summary>
    /// 启动时静默检查一次：普通新版只写托盘 tooltip；
    /// 若任一高于当前版本的 Release 标记为强制更新，则自动下载、校验并拉起更新助手，
    /// 无需用户手动点「软件更新」。
    /// </summary>
    private async Task CheckUpdateOnStartupAsync()
    {
        if (_updateService is null || _forcedUpdateRunning || _exiting)
        {
            return;
        }

        // 只有在强制更新已启动、但最终没有进入退出流程时才复位标志并恢复菜单文案；
        // 下载失败后用户仍可手动点「软件更新」重试，也不会留下「强制更新中…」的假状态。
        var forcedUpdateActive = false;
        try
        {
            var result = await _updateService.CheckAsync(AppVersion.Current).ConfigureAwait(true);
            if (result.Status != UpdateCheckStatus.NewVersion || result.Release is null)
            {
                return;
            }

            if (!result.IsForced)
            {
                _tray?.ShowStatus(result.Message);
                return;
            }

            _forcedUpdateRunning = true;
            forcedUpdateActive = true;
            var release = result.Release;
            _tray?.ShowStatus($"强制更新：正在下载 v{release.Version}…");
            _tray?.SetUpdateMenuText("软件更新：强制更新中…");

            var progress = new Progress<int>(percent =>
            {
                _tray?.SetUpdateMenuText($"软件更新：强制更新 {percent}%");
                _tray?.ShowStatus($"强制更新：正在下载 v{release.Version} {percent}%");
            });

            var downloaded = await _updateService.DownloadReleaseAsync(release, progress)
                .ConfigureAwait(true);

            if (downloaded.InstallerPath is null || !File.Exists(downloaded.InstallerPath))
            {
                _tray?.ShowStatus(downloaded.Message);
                ErrorLog.AppendLine($"强制更新未完成：{downloaded.Message}");
                return;
            }

            var helper = UpdateService.StartInstallerHelper(downloaded.InstallerPath);
            if (helper is null)
            {
                _tray?.ShowStatus("强制更新已下载，但无法启动安装助手，请手动运行安装包");
                return;
            }

            _tray?.ShowStatus($"强制更新：已下载 v{release.Version}，即将自动安装并重启");
            // 已拉起助手并准备退出：保留标志与进度文案，避免退出过渡期菜单点击再下载一份。
            forcedUpdateActive = false;
            ExitApplication();
        }
        catch (Exception ex)
        {
            ErrorLog.AppendException("启动时检查 / 执行强制更新失败", ex);
        }
        finally
        {
            if (forcedUpdateActive)
            {
                _forcedUpdateRunning = false;
                _tray?.SetUpdateMenuText("软件更新(_U)");
            }
        }
    }

    /// <summary>托盘「软件更新」：检查并下载；成功后交给助手进程，旧程序随即退出。</summary>
    private async Task UpdateFromMenuAsync()
    {
        if (_updateService is null)
        {
            return;
        }

        // 强制更新正在下载或已将助手拉起时，不再启动第二次下载 / 安装助手，避免两路竞争。
        if (_forcedUpdateRunning)
        {
            _tray?.ShowStatus("强制更新正在进行中，请稍候…");
            return;
        }

        _tray?.SetUpdateMenuText("软件更新：正在检查…");
        _tray?.ShowStatus("正在检查更新…");

        try
        {
            var progress = new Progress<int>(percent =>
            {
                _tray?.SetUpdateMenuText($"软件更新：下载 {percent}%");
                _tray?.ShowStatus($"正在下载更新 {percent}%");
            });

            var result = await _updateService.PrepareAsync(AppVersion.Current, progress).ConfigureAwait(true);
            _tray?.SetUpdateMenuText("软件更新(_U)");
            _tray?.ShowStatus(result.Message);

            if (result.InstallerPath is null || !File.Exists(result.InstallerPath))
            {
                return;
            }

            var helper = UpdateService.StartInstallerHelper(result.InstallerPath);
            if (helper is null)
            {
                _tray?.ShowStatus("已下载更新，但无法启动安装助手，请手动运行安装包");
                return;
            }

            ExitApplication();
        }
        catch (Exception ex)
        {
            _tray?.SetUpdateMenuText("软件更新(_U)");
            _tray?.ShowStatus($"更新失败：{ex.Message}");
            ErrorLog.AppendException("软件更新失败", ex);
        }
    }

    /// <summary>
    /// 后台加载词库（约 1.5 秒），不阻塞托盘与悬浮板创建。
    /// 放在独立的后台线程上按「拼音 → 笔画 → 英文」顺序加载，并降到 BelowNormal 优先级：
    /// 拼音词库本身就占九成耗时（实测三份并行只比顺序快约 70ms），三线程同时满载会
    /// 与 UI 线程 / 全局低级钩子抢 CPU，低配机器上表现为启动后头几秒拖动发涩、输入卡顿；
    /// BelowNormal 让 UI 始终优先调度，GC 压力也更平缓。
    /// </summary>
    private void LoadInputDataAsync()
    {
        var loader = new Thread(() =>
        {
            try
            {
                // 先让悬浮球完成首帧绘制、给用户最初的操作让路，再开始后台解析。
                Thread.Sleep(300);
                var sw = Stopwatch.StartNew();
                var pinyin = PinyinLexicon.Instance;
                var stroke = StrokeEngine.Instance;
                var english = EnglishLexicon.Instance;
                sw.Stop();
                ErrorLog.AppendLine($"[词库] 后台加载完成，耗时 {sw.ElapsedMilliseconds}ms");
                PostToUiAsync(() => _padViewModel.SetInputEngines(pinyin, stroke, english));
            }
            catch (Exception ex)
            {
                CrashHandler.Report("加载输入词库失败", ex, showWindow: false);
                PostToUiAsync(() => _padViewModel.SetStatus($"输入词库加载失败：{ex.Message}"));
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "LitheTouch.LexiconLoader",
        };
        loader.Start();
    }

    private void PostToUi(Action action)
    {
        try
        {
            if (Dispatcher.HasShutdownStarted)
            {
                return;
            }

            Dispatcher.Invoke(action);
        }
        catch (Exception)
        {
            // 退出过程中 UI 线程可能已经关闭，忽略即可。
        }
    }

    /// <summary>非阻塞版 PostToUi：后台线程不必等 UI 线程处理完再继续。</summary>
    private void PostToUiAsync(Action action)
    {
        try
        {
            if (Dispatcher.HasShutdownStarted)
            {
                return;
            }

            Dispatcher.BeginInvoke(DispatcherPriority.Background, action);
        }
        catch (Exception)
        {
            // 退出过程中 UI 线程可能已经关闭，忽略即可。
        }
    }

    private async Task CheckRecognizerAsync()
    {
        try
        {
            var availability = await _recognizer.CheckAvailabilityAsync();
            _padViewModel.SetAvailability(availability.Message, availability.IsAvailable);

            if (!availability.IsAvailable)
            {
                _tray?.ShowStatus(availability.Message);
            }
        }
        catch (Exception ex)
        {
            CrashHandler.Report("检查 Windows Ink 识别器失败", ex, showWindow: false);
            _padViewModel.SetStatus($"检查识别组件失败：{ex.Message}");
        }
    }

    private bool _exiting;

    private void ExitApplication()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        // 先关掉悬浮球 / 托盘的右键菜单，但不在这里销毁 TaskbarIcon：
        // 退出往往是在菜单项 Click 或托盘 Shell_NotifyIcon 回调中触发的，
        // 若在同一个 Win32 消息里 Dispose 托盘窗口并 Shutdown，Win7 上偶发
        // Explorer 回调重入已释放对象 →「已停止工作，关闭程序」。
        // 推迟到后台 Dispatcher 消息，等当前菜单 / 托盘回调完全出栈后再拆。
        try
        {
            _ball?.CloseMenu();
            _tray?.CloseMenu();
        }
        catch (Exception ex)
        {
            CrashHandler.Report("关闭右键菜单失败", ex, showWindow: false);
        }

        Dispatcher.BeginInvoke(new Action(ExitCore), DispatcherPriority.Background);
    }

    private void ExitCore()
    {
        if (_pad is not null)
        {
            try
            {
                _pad.AllowClose();
                _pad.Close();
            }
            catch (Exception ex)
            {
                CrashHandler.Report("关闭手写板失败", ex, showWindow: false);
            }
        }

        try
        {
            Shutdown();
        }
        catch (Exception ex)
        {
            CrashHandler.Report("退出应用失败", ex, showWindow: false);
            Environment.Exit(0);
        }
    }
}
