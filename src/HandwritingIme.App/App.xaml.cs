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

    // 收起抑制：手指/鼠标正按在面板内，或刚成功上屏后的静默期，焦点 watcher 不收起面板。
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
    private bool _padVisible;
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

        // 开机启动：默认开启，首次运行/设置变更后按设置同步注册表 Run 项。
        // 开启但旧值失效（无引号 / 内部程序集名 / 指向不存在的路径）时重新写入纠正。
        if (_settings.AutoStart && !AutoStartService.IsConfiguredCorrectly())
        {
            AutoStartService.Apply(true);
        }
        else if (!_settings.AutoStart)
        {
            AutoStartService.Apply(false);
        }

        ApplyTheme(_settings.Theme);
        ApplyKeyStyle(_settings.KeyStyle);
        // 「自动」主题依赖按键样式，必须在皮肤确定后重新解析一次。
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
        var pad = new HandwritingPadWindow(_padViewModel);
        pad.SourceInitialized += (_, _) => _commitService.PadHandle = WindowInterop.GetHandle(pad);
        _pad = pad;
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
                var tray = TrayService.TryCreate(_settings.Hotkey, out var error, _settings.IconTone);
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
        try
        {
            action();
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
        try
        {
            _commitService?.StopTracking();
            _focusWatcher?.Stop();
            _ballIdleTimer?.Stop();
            _speechController?.Dispose();
            _keyboardHook?.Dispose();
            _mouseClickHook?.Dispose();
            _hotkey?.Dispose();
            _modeHotkey?.Dispose();
            _ball?.Close();
            _tray?.Dispose();
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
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
    /// positionNearCursor 为 null 时跟随「显示在点击位置」设置；传 false 表示保持面板当前位置不变。
    /// 键盘风格预览传 false，避免换风格时把手写板挪到光标处。
    /// </summary>
    private void ShowPad(bool captureTarget, bool? positionNearCursor = null)
    {
        // 任何弹出入口（点击文本框 / 热键 / 悬浮球 / 托盘）都算一次输入活动。
        NotifyBallActivity();
        if (_pad is null)
        {
            return;
        }

        try
        {
            if (captureTarget)
            {
                // 必须在手写板显示之前记录前台窗口，它就是上屏目标。
                _commitService.CaptureForegroundWindow();
            }

            _commitService.PadHandle = WindowInterop.GetHandle(_pad);
            _padViewModel.RefreshTargetHint();
            var nearCursor = positionNearCursor ?? _settings.ShowPadAtClickPosition;
            _pad.ShowPad(nearCursor);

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

    private bool ShouldSuppressHide()
    {
        if (Volatile.Read(ref _padInteractDepth) > 0)
        {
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
            _padVisible = false;
            _keyboardHook?.Stop();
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
        hook.Start();
        _mouseClickHook = hook;
    }

    /// <summary>
    /// 只有用户真的按下鼠标 / 触屏，并且点中的是可编辑区域时才自动弹出；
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

        if (!_settings.AutoPopupOnEditText || _padVisible)
        {
            return;
        }

        if (e.IsTouch ? !_settings.AutoPopupOnTouchClick : !_settings.AutoPopupOnMouseClick)
        {
            return;
        }

        PostToUi(() => TryAutoPopupByClick(e.X, e.Y));
    }

    private void TryAutoPopupByClick(int x, int y)
    {
        if (!_settings.AutoPopupOnEditText || _padVisible)
        {
            return;
        }

        var point = new Point(x, y);
        try
        {
            var element = AutomationElement.FromPoint(point);
            if (element.Current.ProcessId == NmCompat.ProcessId)
            {
                return; // 自己的面板 / 设置窗口不触发。
            }

            if (IsTextEntryTarget(element) || (_settings.AutoPopupOnCaret && IsCaretAt(point)))
            {
                ShowPad(captureTarget: true);
            }
        }
        catch (Exception)
        {
            // 某些控件不提供 UI Automation 信息，静默跳过；其它触发方式仍可用。
        }
    }

    private static bool IsCaretAt(Point point)
    {
        var foreground = WindowInterop.GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return false;
        }

        var threadId = NativeMethods.GetWindowThreadProcessId(foreground, out _);
        var info = new NativeMethods.GUITHREADINFO
        {
            cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.GUITHREADINFO>(),
        };
        if (!NativeMethods.GetGUIThreadInfo(threadId, ref info) || info.hwndCaret == IntPtr.Zero)
        {
            return false;
        }

        return point.X >= info.rcCaret.Left && point.X <= info.rcCaret.Right
               && point.Y >= info.rcCaret.Top && point.Y <= info.rcCaret.Bottom;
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

    /// <summary>
    /// 系统 / 输入法基础设施进程：没有用户可输入窗口，UIA 焦点落到它们是瞬态副作用，
    /// 不能当作“用户切到别的应用”而收起面板。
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
            return false;
        }
    }

    private void OnFocusWatcherTick(object? sender, EventArgs e)
    {
        AutomationElement? focused;
        AutomationElement.AutomationElementInformation focusedInfo;
        try
        {
            focused = AutomationElement.FocusedElement;
            // Current 每次访问都是一次 COM 跨进程调用，取一次复用给后续字段。
            focusedInfo = focused?.Current ?? default;
            if (focused is null || focusedInfo.ProcessId == NmCompat.ProcessId)
            {
                return; // 自己的设置输入框 / 面板不触发自动弹出。
            }
        }
        catch (Exception)
        {
            return; // 部分控件不支持 UI Automation，跳过即可。
        }

        var isTextTarget = IsTextEntryTarget(focused);
        var handle = IntPtr.Zero;
        try
        {
            handle = new IntPtr(focusedInfo.NativeWindowHandle);
        }
        catch (Exception)
        {
            // 句柄可能不可用，但 ControlType / Pattern 仍可判断。
        }

        if (isTextTarget)
        {
            // 只要焦点曾经离开过文本框，再回到同一个输入框也应当重新弹出。
            var reentered = !_watcherSawTextTarget;
            _watcherSawTextTarget = true;
            if (!_settings.AutoPopupOnEditText || !_settings.AutoPopupOnFocus || _padVisible)
            {
                return;
            }

            if (!reentered && handle == _lastAutoPopupHandle)
            {
                return;
            }

            _lastAutoPopupHandle = handle;
            PostToUi(() => ShowPad(captureTarget: true));
            return;
        }

        // 焦点离开输入框：只有在之前确实进入过文本框时才处理。
        // 无论是否开启「离开自动收起」，都要清掉已弹出标记；否则回到同一个输入框时
        // 会因为 handle 与 _lastAutoPopupHandle 相同而不再弹出。
        // 直接用「任意非 Edit 焦点」判断会误关面板（Word / 浏览器文档区是 Document，
        // 悬浮球打开面板后点任务栏也会被误判为离开文本框）。
        if (_watcherSawTextTarget)
        {
            _watcherSawTextTarget = false;
            _lastAutoPopupHandle = IntPtr.Zero;
            // 系统进程（csrss / ctfmon 等）的焦点是上屏时的瞬态副作用，不代表用户离开。
            if (IsSystemProcess((uint)focused.Current.ProcessId))
            {
                return;
            }
            // 手指在面板内 / 刚成功上屏的静默期内不收起：上屏会短暂改变焦点。
            if (ShouldSuppressHide())
            {
                return;
            }
            if (_settings.HideOnFocusLeave && _padVisible)
            {
                PostToUi(HidePad);
            }
        }
    }

    /// <summary>
    /// 判断焦点元素是否是可输入文本的目标。除 Edit 外，还包括文档类控件
    /// （Word / 浏览器输入框常暴露为 Document）以及可写 ValuePattern 的自定义输入框。
    /// </summary>
    private static bool IsTextEntryTarget(AutomationElement element)
    {
        try
        {
            var type = element.Current.ControlType;
            if (type == ControlType.Edit || type == ControlType.Document)
            {
                return true;
            }

            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var valuePattern)
                && valuePattern is ValuePattern value
                && !value.Current.IsReadOnly)
            {
                return true;
            }

            return element.TryGetCurrentPattern(TextPattern.Pattern, out var textPattern)
                && textPattern is not null;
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
        ball.ApplyAppearance(_settings.LockFloatingBall, _settings.FloatingBallOpacity, _settings.FloatingBallScale, _settings.FloatingBallShape);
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
        ApplyKeyStyle(_settings.KeyStyle);
        ThemeService.Apply(_settings.Theme, _settings.KeyStyle);
        AccentColorService.Apply(_settings.IconTone);

        // 面板尺寸走 ResizePanel（带 clamp + 布局刷新），其余视觉字段交给轻量刷新。
        _padViewModel.ApplyVisualPreview(_settings);
        _ball?.SetIconTone(_settings.IconTone);
        _ball?.ApplyAppearance(_settings.LockFloatingBall, _settings.FloatingBallOpacity, _settings.FloatingBallScale, _settings.FloatingBallShape);
        _tray?.SetIconTone(_settings.IconTone);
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
        _ball?.ApplyAppearance(_settings.LockFloatingBall, _settings.FloatingBallOpacity, _settings.FloatingBallScale, _settings.FloatingBallShape);
        _tray?.SetIconTone(_settings.IconTone);
        _tray?.SetTrayVisible(_settings.ShowTrayIcon);
        UpdateKeyboardHook();
        UpdateFocusWatcher();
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

    /// <summary>启动时只静默检查一次；发现新版写入托盘 tooltip，不自动下载安装。</summary>
    private async Task CheckUpdateOnStartupAsync()
    {
        if (_updateService is null)
        {
            return;
        }

        try
        {
            var result = await _updateService.CheckAsync(AppVersion.Current).ConfigureAwait(true);
            if (result.Status == UpdateCheckStatus.NewVersion)
            {
                _tray?.ShowStatus(result.Message);
            }
        }
        catch (Exception ex)
        {
            ErrorLog.AppendException("启动时检查更新失败", ex);
        }
    }

    /// <summary>托盘「软件更新」：检查并下载；成功后交给助手进程，旧程序随即退出。</summary>
    private async Task UpdateFromMenuAsync()
    {
        if (_updateService is null)
        {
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

    /// <summary>后台加载词库（约 2–3 秒），不阻塞托盘与悬浮板创建。</summary>
    private void LoadInputDataAsync()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                // 三份内置词库互不依赖，并行加载把就绪耗时从「三者之和」压到「最慢的一份」，
                // 同时减少启动瞬间对 UI 线程的 CPU 争用。
                var sw = Stopwatch.StartNew();
                var pinyinTask = Task.Run(() => PinyinLexicon.Instance);
                var strokeTask = Task.Run(() => StrokeEngine.Instance);
                var englishTask = Task.Run(() => EnglishLexicon.Instance);
                await Task.WhenAll(pinyinTask, strokeTask, englishTask).ConfigureAwait(false);
                sw.Stop();
                ErrorLog.AppendLine($"[词库] 并行加载完成，耗时 {sw.ElapsedMilliseconds}ms");
                PostToUi(() => _padViewModel.SetInputEngines(
                    pinyinTask.Result, strokeTask.Result, englishTask.Result));
            }
            catch (Exception ex)
            {
                CrashHandler.Report("加载输入词库失败", ex, showWindow: false);
                PostToUi(() => _padViewModel.SetStatus($"输入词库加载失败：{ex.Message}"));
            }
        });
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

    private void ExitApplication()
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

        Shutdown();
    }
}
