using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using HandwritingIme.App.Interop;
using HandwritingIme.App.Services;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Views;

public sealed class FloatingBallMovedEventArgs : EventArgs
{
    public double Left { get; init; }

    public double Top { get; init; }

    public BallDockEdge Edge { get; init; }

    /// <summary>窗口左上角的物理像素坐标（跨显示器 / 高 DPI 恢复时优先使用）。</summary>
    public double PhysicalX { get; init; }

    public double PhysicalY { get; init; }
}

/// <summary>
/// 可拖动的悬浮球：置顶、半透明、拖到屏幕边缘自动吸附；单击打开手写板，右键弹出菜单。
/// 与手写板一样使用 WS_EX_NOACTIVATE，点击不会抢走目标窗口的焦点。
/// </summary>
public partial class FloatingBallWindow : Window
{
    public const double BallSize = 56;

    private bool _dragging;
    private bool _moved;
    private double _dragOriginScreenX;
    private double _dragOriginScreenY;
    private double _dragScale = 1;
    private double _dragLeft;
    private double _dragTop;
    private BallDockEdge _edge = BallDockEdge.None;
    private bool _locked;
    private FloatingBallShape _shape = FloatingBallShape.Round;
    private FloatingBallIcon _icon = FloatingBallIcon.Pen;

    public FloatingBallWindow()
    {
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
    }

    public event EventHandler? OpenPadRequested;

    public event EventHandler? SwitchModeRequested;

    public event EventHandler? SettingsRequested;

    public event EventHandler? HideBallRequested;

    /// <summary>右键菜单"退出"：完整退出程序（与托盘退出一致）。</summary>
    public event EventHandler? ExitRequested;

    /// <summary>拖动结束并吸边后触发，携带最终位置。</summary>
    public event EventHandler<FloatingBallMovedEventArgs>? Moved;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        WindowInterop.ApplyNonActivatingStyles(this);

        var source = PresentationSource.FromVisual(this) as HwndSource;
        source?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WmMouseActivate)
        {
            handled = true;
            return new IntPtr(NativeMethods.MaNoActivate);
        }

        return IntPtr.Zero;
    }

    /// <summary>按 DIP 位置显示（首次显示或恢复持久化位置时调用）。</summary>
    public void ShowAt(FloatingBallPosition position)
    {
        Left = position.Left;
        Top = position.Top;
        _edge = position.Edge;

        if (!IsVisible)
        {
            Show();
        }

        WindowInterop.BringToTopWithoutActivation(this);
    }

    /// <summary>计算“物理像素”位置：用于在不同 DPI 的显示器之间正确恢复。</summary>
    public (double X, double Y) GetPhysicalPosition()
    {
        try
        {
            var point = PointToScreen(new Point(0, 0));
            return (point.X, point.Y);
        }
        catch (Exception)
        {
            return (Left, Top);
        }
    }

    /// <summary>当前实际尺寸（DIP），窗口缩放/字号变化时以 ActualWidth 为准。</summary>
    public double CurrentSize => ActualWidth > 1 ? ActualWidth : BallSize;

    /// <summary>
    /// 切换悬浮球图标配色：与托盘共用同一个 <see cref="IconTone"/>，保证两处同步。
    /// 图标加载失败时回退显示“手”字。
    /// </summary>
    public void SetIconTone(IconTone tone)
    {
        _lastTone = tone;
        SetIcon(tone, _shape, _icon);
    }

    /// <summary>切换悬浮球图案（手写笔 / 鼠标），配色沿用当前 tone。</summary>
    public void SetIcon(FloatingBallIcon icon)
    {
        _icon = icon;
        SetIcon(_lastTone, _shape, icon);
    }

    private void SetIcon(IconTone tone, FloatingBallShape shape, FloatingBallIcon icon)
    {
        var image = IconThemeService.TryCreateFloatingImage(tone, shape, icon);
        if (image is null)
        {
            BallImage.Source = null;
            BallFallback.Visibility = Visibility.Visible;
            return;
        }

        BallImage.Source = image;
        BallFallback.Visibility = Visibility.Collapsed;
    }

    /// <summary>应用悬浮球外观：锁定拖动、透明度、缩放、外形与图案（与托盘无关）。</summary>
    public void ApplyAppearance(bool locked, double opacity, double scale, FloatingBallShape shape,
        FloatingBallIcon? icon = null)
    {
        _locked = locked;
        var shapeChanged = _shape != shape || (icon is not null && _icon != icon.Value);
        _shape = shape;
        if (icon is not null)
        {
            _icon = icon.Value;
        }
        var size = Math.Round(BallSize * NmCompat.Clamp(scale, 0.7, 1.5), 1);
        Width = size;
        Height = size;
        BallRoot.Width = size;
        BallRoot.Height = size;
        BallBorder.Width = size;
        BallBorder.Height = size;
        // 图片本身带圆底 / 圆角方底，外层圆角仅用于裁剪，避免方形图露出圆角外的直角。
        BallBorder.CornerRadius = shape == FloatingBallShape.Square
            ? new CornerRadius(Math.Round(size * 0.22, 1))
            : new CornerRadius(size / 2);
        BallImage.Width = size;
        BallImage.Height = size;
        BallRoot.Opacity = NmCompat.Clamp(opacity, 0.2, 1.0);

        if (shapeChanged && IsInitialized)
        {
            var tone = _lastTone;
            SetIcon(tone, shape, _icon);
        }
    }

    private IconTone _lastTone = IconTone.Blue;

    private void OnBallMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        _dragging = true;
        _moved = false;
        // 以屏幕物理像素记录拖动起点：窗口 Left/Top 是 DIP，拖动中窗口一移动，
        // 若改用 e.GetPosition(this)（相对窗口自身的坐标）算位移会被窗口移动抵消，
        // 表现为"拖不动 / 不跟手"。屏幕坐标独立于窗口位置，不会自我抵消。
        if (WindowInterop.TryGetCursorPosition(out var screenX, out var screenY))
        {
            _dragOriginScreenX = screenX;
            _dragOriginScreenY = screenY;
            _dragScale = WindowInterop.GetScaleFactorAt(screenX, screenY);
        }
        else
        {
            _dragOriginScreenX = Left;
            _dragOriginScreenY = Top;
            _dragScale = 1;
        }
        if (_dragScale <= 0)
        {
            _dragScale = 1;
        }
        _dragLeft = Left;
        _dragTop = Top;
        BallRoot.CaptureMouse();
        e.Handled = true;
    }

    private void OnBallMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || _locked || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        if (!WindowInterop.TryGetCursorPosition(out var screenX, out var screenY))
        {
            return;
        }

        // 屏幕物理位移 ÷ DPI = DIP 位移，加到拖动开始时的 Left/Top 上。
        // 用屏幕坐标而非 e.GetPosition(this)，窗口移动不会反过来影响位移计算，跟手。
        var dx = (screenX - _dragOriginScreenX) / _dragScale;
        var dy = (screenY - _dragOriginScreenY) / _dragScale;

        if (!_moved && Math.Abs(dx) + Math.Abs(dy) < 4)
        {
            return;
        }

        _moved = true;
        Left = _dragLeft + dx;
        Top = _dragTop + dy;
        e.Handled = true;
    }

    private void OnBallMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        BallRoot.ReleaseMouseCapture();
        e.Handled = true;

        if (!_moved)
        {
            // 单击：打开 / 隐藏手写板。
            OpenPadRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        SnapAndReport();
    }

    private void OnBallRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;

        var menu = new ContextMenu { PlacementTarget = BallRoot, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };

        var openItem = new MenuItem { Header = "打开手写板(_O)" };
        openItem.Click += (_, _) => OpenPadRequested?.Invoke(this, EventArgs.Empty);

        var modeItem = new MenuItem { Header = "切换输入模式(_M)" };
        modeItem.Click += (_, _) => SwitchModeRequested?.Invoke(this, EventArgs.Empty);

        var settingsItem = new MenuItem { Header = "设置(_S)..." };
        settingsItem.Click += (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty);

        var hideItem = new MenuItem { Header = "隐藏悬浮球(_H)" };
        hideItem.Click += (_, _) => HideBallRequested?.Invoke(this, EventArgs.Empty);

        var exitItem = new MenuItem { Header = "退出轻格手写(_X)" };
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        menu.Items.Add(openItem);
        menu.Items.Add(modeItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(hideItem);
        menu.Items.Add(exitItem);

        menu.IsOpen = true;
    }

    /// <summary>把窗口坐标换算成当前显示器的工作区（DIP），再做吸边。</summary>
    private void SnapAndReport()
    {
        var size = CurrentSize;
        var (physicalX, physicalY) = GetPhysicalPosition();
        var scale = WindowInterop.GetScaleFactorAt((int)physicalX, (int)physicalY);
        if (scale <= 0)
        {
            scale = 1;
        }

        var workPixels = WindowInterop.GetWorkingAreaPixels(
            (int)(physicalX + (size * scale / 2)),
            (int)(physicalY + (size * scale / 2)));

        var workDip = new RectD(
            workPixels.X / scale,
            workPixels.Y / scale,
            workPixels.Width / scale,
            workPixels.Height / scale);

        var snapped = FloatingBallPlacement.Resolve(Left, Top, size, workDip);
        Left = snapped.Left;
        Top = snapped.Top;
        _edge = snapped.Edge;

        var (finalX, finalY) = GetPhysicalPosition();
        Moved?.Invoke(this, new FloatingBallMovedEventArgs
        {
            Left = snapped.Left,
            Top = snapped.Top,
            Edge = snapped.Edge,
            PhysicalX = finalX,
            PhysicalY = finalY,
        });
    }

    /// <summary>恢复上次位置：优先用物理坐标（跨 DPI 正确），失败则回落到 DIP 默认位置。</summary>
    public FloatingBallPosition RestorePosition(AppSettings settings)
    {
        var size = CurrentSize;

        if (settings.FloatingBallPhysicalX is { } physicalX && settings.FloatingBallPhysicalY is { } physicalY)
        {
            var scale = WindowInterop.GetScaleFactorAt((int)physicalX, (int)physicalY);
            if (scale <= 0)
            {
                scale = 1;
            }

            var workPixels = WindowInterop.GetWorkingAreaPixels(
                (int)(physicalX + (size * scale / 2)),
                (int)(physicalY + (size * scale / 2)));

            var workDip = new RectD(
                workPixels.X / scale,
                workPixels.Y / scale,
                workPixels.Width / scale,
                workPixels.Height / scale);

            var left = physicalX / scale;
            var top = physicalY / scale;
            if (workDip.Contains(left + (size / 2), top + (size / 2)))
            {
                return FloatingBallPlacement.Resolve(left, top, size, workDip);
            }
        }

        // 没有任何记录 / 记录点已经在可见区域外：回落到主屏右侧居中。
        var workArea = SystemParameters.WorkArea;
        var primary = new RectD(workArea.X, workArea.Y, workArea.Width, workArea.Height);

        if (settings.FloatingBallLeft is { } leftDip && settings.FloatingBallTop is { } topDip)
        {
            return FloatingBallPlacement.Restore(leftDip, topDip, size, primary);
        }

        return FloatingBallPlacement.DefaultPosition(size, primary);
    }
}
