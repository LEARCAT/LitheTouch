using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HandwritingIme.App.ViewModels;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Views;

/// <summary>设置窗口。热键通过"按键捕获"输入，避免用户手输文本格式出错。</summary>
public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

        InitializeComponent();
        DataContext = viewModel;

        _viewModel.Saved += OnSaved;
        _viewModel.Cancelled += OnCancelled;

        // 点击设置窗口时换到手写板之上；写字板点击时再换回来。
        Activated += (_, _) => (Application.Current as App)?.BringSettingsAbovePad(this);
    }

    /// <summary>保存后的新设置（用户取消时为 null）。</summary>
    public AppSettings? Result { get; private set; }

    private void OnSaved(object? sender, AppSettings settings)
    {
        Result = settings;
        Close();
    }

    private void PasteLicenseCode_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                _viewModel.LicenseCodeInput = Clipboard.GetText().Trim();
            }
        }
        catch
        {
            _viewModel.LicenseStatusMessage = "读取剪贴板失败，请手动粘贴";
        }
    }

    private void OnHyperlinkRequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // 无默认浏览器 / 邮件客户端时忽略，不影响设置窗口。
        }
        e.Handled = true;
    }

    /// <summary>
    /// 已授权时进入「软件授权」直接展示授权状态页，避免用户先看到协议/注意事项。
    /// </summary>
    private void OnSettingsTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // SelectionChanged 会冒泡：软件授权内部的三个子页签切换也会走到这里。
        // 只处理左侧主导航自身的切换，否则点击「许可协议/注意事项」会被立刻重置回授权页。
        if (!ReferenceEquals(e.OriginalSource, SettingsTabControl))
        {
            return;
        }

        if (SettingsTabControl.SelectedIndex == 9 && LicenseSubTabControl is not null && _viewModel.IsActivated)
        {
            LicenseSubTabControl.SelectedIndex = 2;
        }
    }

    /// <summary>
    /// 底部「授权」按钮：先带用户去授权页填写机器码/授权码；已经在授权页时才真正执行激活。
    /// 已授权时按钮仅作为状态展示，跳到授权页即可，不重复激活。
    /// </summary>
    private void OnLicenseActionClick(object sender, RoutedEventArgs e)
    {
        if (LicenseSubTabControl.SelectedIndex != 2)
        {
            LicenseSubTabControl.SelectedIndex = 2;
            return;
        }

        if (_viewModel.IsActivated)
        {
            return;
        }

        _viewModel.ActivateLicenseCommand.Execute(null);
    }

    private void OnBrowseWhisperModel(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择 Whisper 模型（ggml-*.bin）",
            Filter = "Whisper 模型 (*.bin)|*.bin|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) == true)
        {
            _viewModel.WhisperModelPath = dialog.FileName;
        }
    }

    private void OnCancelled(object? sender, EventArgs e)
    {
        Result = null;
        Close();
    }

    /// <summary>自绘标题栏拖动（WindowStyle=None 时没有系统标题栏）。</summary>
    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsInsideTitleButton(e.OriginalSource as DependencyObject))
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 鼠标已经抬起时 DragMove 会抛异常，忽略即可。
        }
    }

    private static bool IsInsideTitleButton(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is Button)
            {
                return true;
            }

            if (element is Window)
            {
                break;
            }

            element = element is Visual || element is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }

        return false;
    }

    // 自绘标题栏触摸拖动：Win7 上 DragMove 对触摸不可靠，改用触点位移直接改窗口坐标。
    private int _titleTouchId = -1;
    private int _closeTouchId = -1;
    private Point _titleTouchOrigin;
    private Point _windowOrigin;

    private void OnTitleBarTouchDown(object sender, TouchEventArgs e)
    {
        // 关闭按钮：触摸不提升为鼠标事件，Button.Click 不会触发；
        // 这里单独记住触点，抬起时直接关闭，避免标题栏拖动吞掉触摸。
        if (IsInsideTitleButton(e.OriginalSource as DependencyObject))
        {
            if (_closeTouchId == -1)
            {
                _closeTouchId = e.TouchDevice.Id;
                e.Handled = true;
            }
            return;
        }

        if (_titleTouchId != -1)
        {
            return;
        }

        _titleTouchId = e.TouchDevice.Id;
        _titleTouchOrigin = e.GetTouchPoint(this).Position;
        _windowOrigin = new Point(Left, Top);
        e.Handled = true;
    }

    private void OnTitleBarTouchMove(object sender, TouchEventArgs e)
    {
        if (e.TouchDevice.Id != _titleTouchId)
        {
            return;
        }

        var current = e.GetTouchPoint(this).Position;
        Left = _windowOrigin.X + (current.X - _titleTouchOrigin.X);
        Top = _windowOrigin.Y + (current.Y - _titleTouchOrigin.Y);
        e.Handled = true;
    }

    private void OnTitleBarTouchUp(object sender, TouchEventArgs e)
    {
        if (e.TouchDevice.Id == _closeTouchId)
        {
            _closeTouchId = -1;
            e.Handled = true;
            OnCloseClick(sender, new RoutedEventArgs());
            return;
        }

        if (e.TouchDevice.Id != _titleTouchId)
        {
            return;
        }

        _titleTouchId = -1;
        e.Handled = true;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Result = null;
        Close();
    }

    // 滑块触摸拖动：Win7 上 WPF Slider 的 Thumb 对触摸拖动不可靠，
    // 直接按触点在轨道上的比例换算 Value，并捕获触点保证跟手。
    private static void UpdateSliderFromTouch(Slider slider, TouchEventArgs e)
    {
        if (slider.Template.FindName("PART_Track", slider) is not System.Windows.Controls.Primitives.Track track)
        {
            return;
        }

        var width = track.ActualWidth;
        if (width <= 0)
        {
            return;
        }

        var x = e.GetTouchPoint(track).Position.X;
        var ratio = x <= 0 ? 0d : x >= width ? 1d : x / width;
        slider.Value = slider.Minimum + ratio * (slider.Maximum - slider.Minimum);
    }

    private void OnSliderTouchDown(object sender, TouchEventArgs e)
    {
        if (sender is Slider slider && slider.IsEnabled)
        {
            UpdateSliderFromTouch(slider, e);
            e.TouchDevice.Capture(slider);
            e.Handled = true;
        }
    }

    private void OnSliderTouchMove(object sender, TouchEventArgs e)
    {
        if (sender is Slider slider && e.TouchDevice.Captured == slider)
        {
            UpdateSliderFromTouch(slider, e);
            e.Handled = true;
        }
    }

    private void OnSliderTouchUp(object sender, TouchEventArgs e)
    {
        if (sender is Slider slider && e.TouchDevice.Captured == slider)
        {
            slider.ReleaseTouchCapture(e.TouchDevice);
            e.Handled = true;
        }
    }

    private enum HotkeyCaptureTarget { None, Main, Mode }

    private HotkeyCaptureTarget _captureTarget = HotkeyCaptureTarget.None;

    private void OnHotkeyBoxMouseDown(object sender, MouseButtonEventArgs e) => BeginHotkeyCapture(HotkeyBox, HotkeyCaptureTarget.Main);

    private void OnModeHotkeyBoxMouseDown(object sender, MouseButtonEventArgs e) => BeginHotkeyCapture(ModeHotkeyBox, HotkeyCaptureTarget.Mode);

    /// <summary>
    /// 点击快捷键框进入捕获模式。窗口级 PreviewKeyDown 统一接管按键，
    /// 不依赖 TextBox 是否真正拿到键盘焦点；同时临时关闭 IME，避免中文候选窗吞掉组合键。
    /// </summary>
    private void BeginHotkeyCapture(TextBox box, HotkeyCaptureTarget target)
    {
        _captureTarget = target;
        InputMethod.SetIsInputMethodEnabled(box, false);
        InputMethod.SetPreferredImeState(box, InputMethodState.Off);
        Keyboard.Focus(box);
        box.Text = "请按下组合键…";
        _viewModel.ErrorMessage = null;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_captureTarget == HotkeyCaptureTarget.None)
        {
            return;
        }
        CaptureHotkey(e, isModeHotkey: _captureTarget == HotkeyCaptureTarget.Mode);
    }

    private void OnHotkeyLostFocus(object sender, RoutedEventArgs e)
    {
        if (_captureTarget == HotkeyCaptureTarget.Main)
        {
            EndHotkeyCapture(HotkeyBox, _viewModel.HotkeyText);
        }
    }

    private void OnModeHotkeyLostFocus(object sender, RoutedEventArgs e)
    {
        if (_captureTarget == HotkeyCaptureTarget.Mode)
        {
            EndHotkeyCapture(ModeHotkeyBox, _viewModel.ModeHotkeyText);
        }
    }

    private void EndHotkeyCapture(TextBox box, string text)
    {
        _captureTarget = HotkeyCaptureTarget.None;
        box.Text = text;
        InputMethod.SetIsInputMethodEnabled(box, true);
    }

    private void CaptureHotkey(KeyEventArgs e, bool isModeHotkey)
    {
        e.Handled = true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        // Esc 取消本次捕获，恢复原热键。
        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            var cancelBox = _captureTarget == HotkeyCaptureTarget.Mode ? ModeHotkeyBox : HotkeyBox;
            EndHotkeyCapture(cancelBox, _captureTarget == HotkeyCaptureTarget.Mode
                ? _viewModel.ModeHotkeyText
                : _viewModel.HotkeyText);
            return;
        }

        // 只按下修饰键时不生成热键，等主键。
        if (key is Key.LeftCtrl or Key.RightCtrl
            or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin
            or Key.None)
        {
            return;
        }

        var virtualKey = KeyInterop.VirtualKeyFromKey(key);
        if (virtualKey == 0)
        {
            return;
        }

        var modifiers = HotkeyModifiers.None;
        var current = Keyboard.Modifiers;
        if (current.HasFlag(ModifierKeys.Control))
        {
            modifiers |= HotkeyModifiers.Control;
        }

        if (current.HasFlag(ModifierKeys.Alt))
        {
            modifiers |= HotkeyModifiers.Alt;
        }

        if (current.HasFlag(ModifierKeys.Shift))
        {
            modifiers |= HotkeyModifiers.Shift;
        }

        if (current.HasFlag(ModifierKeys.Windows))
        {
            modifiers |= HotkeyModifiers.Win;
        }

        var gesture = new HotkeyGesture(modifiers, virtualKey);
        if (!gesture.HasModifier)
        {
            _viewModel.ErrorMessage = "请至少按住 Ctrl / Alt / Shift / Win 之一再按主键";
            return;
        }

        if (!HotkeyParser.TryParse(HotkeyParser.Format(gesture), out _))
        {
            _viewModel.ErrorMessage = "该按键无法注册为全局热键，请换一个";
            return;
        }

        if (isModeHotkey)
        {
            _viewModel.SetModeHotkey(gesture);
            EndHotkeyCapture(ModeHotkeyBox, _viewModel.ModeHotkeyText);
        }
        else
        {
            _viewModel.SetHotkey(gesture);
            EndHotkeyCapture(HotkeyBox, _viewModel.HotkeyText);
        }
    }
}
