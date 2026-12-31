using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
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
    private bool _dragHwndCaptured;
    // 触摸拖动 / 轻点走独立状态：触摸不会产生 Win32 鼠标捕获与光标位移，
    // 不能复用 SetCapture + GetCursorPos 的鼠标路径。
    private bool _touchDragging;
    private bool _touchMoved;
    private int _touchDragId = -1;
    private int _touchRawId = -1;
    private bool _touchLongPressed;
    private DispatcherTimer? _touchLongPressTimer;
    private readonly TouchRawTracker _touchRaw = new();
    private double _touchOriginX;
    private double _touchOriginY;
    private double _touchDragScale = 1;
    private double _touchLeft;
    private double _touchTop;
    private double _dragOriginScreenX;
    private double _dragOriginScreenY;
    private double _dragScale = 1;
    private double _dragLeft;
    private double _dragTop;
    private BallDockEdge _edge = BallDockEdge.None;
    private bool _locked;
    private FloatingBallShape _shape = FloatingBallShape.Round;
    private FloatingBallIcon _icon = FloatingBallIcon.Default;

    public FloatingBallWindow()
    {
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
    }

    /// <summary>悬浮球单击：打开 / 隐藏手写板。</summary>
    public event EventHandler? OpenPadRequested;

    public event EventHandler? SettingsRequested;

    /// <summary>右键菜单「点击弹出」：点击文本框弹出键盘开关变化。</summary>
    public event EventHandler<bool>? AutoPopupOnEditTextChanged;

    /// <summary>右键菜单「离焦关闭」：点击文本框外关闭键盘开关变化。</summary>
    public event EventHandler<bool>? HideOnFocusLeaveChanged;

    /// <summary>菜单打开时读取自动弹出开关当前状态（由 App 注入，避免悬浮球依赖设置服务）。</summary>
    public Func<bool>? AutoPopupOnEditTextProvider { get; set; }

    public Func<bool>? HideOnFocusLeaveProvider { get; set; }

    /// <summary>右键菜单"退出"：完整退出程序（与托盘退出一致）。</summary>
    public event EventHandler? ExitRequested;

    /// <summary>拖动结束并吸边后触发，携带最终位置。</summary>
    public event EventHandler<FloatingBallMovedEventArgs>? Moved;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        WindowInterop.ApplyNonActivatingStyles(this);

        var handle = WindowInterop.GetHandle(this);
        var source = handle != IntPtr.Zero ? HwndSource.FromHwnd(handle) : null;
        source?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // 先记录原始触点屏幕坐标（不标记 Handled），供触摸拖动使用。
        _touchRaw.TryHandleMessage(msg, wParam, lParam);

        if (msg == NativeMethods.WmMouseActivate)
        {
            handled = true;
            return new IntPtr(NativeMethods.MaNoActivate);
        }

        // Win32 捕获拖动：每 WM_MOUSEMOVE 立即同步窗口位置，不走 WPF 命中测试 / 状态门控，
        // 指针移出悬浮球小窗口也不会丢消息，显著改善「不跟手」。
        if (msg == NativeMethods.WmMouseMove && _dragging)
        {
            ApplyBallDragDelta();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == NativeMethods.WmLButtonUp && _dragging)
        {
            var wasMoved = _moved;
            EndBallDrag();
            handled = true;
            if (!wasMoved)
            {
                OpenPadRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                SnapAndReport();
            }

            return IntPtr.Zero;
        }

        if (msg == NativeMethods.WmCaptureChanged && _dragHwndCaptured)
        {
            EndBallDrag(releaseCapture: false);
            handled = true;
            return IntPtr.Zero;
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

    /// <summary>切换悬浮球图案（默认 / 手写笔 / 鼠标），配色沿用当前 tone。</summary>
    public void SetIcon(FloatingBallIcon icon)
    {
        _icon = icon;
        SetIcon(_lastTone, _shape, icon);
    }

    private void SetIcon(IconTone tone, FloatingBallShape shape, FloatingBallIcon icon)
    {
        // 按悬浮球当前显示尺寸 × 系统 DPI 解码图标：解码一次到目标物理像素，
        // 避免 WPF 再把小位图放大导致边缘锯齿。尺寸变化时会重新调用本方法。
        var dpi = 1d;
        try
        {
            var actual = System.Windows.Media.VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if (actual > 0)
            {
                dpi = actual;
            }
        }
        catch (Exception)
        {
            // 窗口尚未挂到 PresentationSource 时 GetDpi 不可用，按 100% 处理。
        }
        var displayPixels = (int)Math.Ceiling(CurrentSize * dpi);
        var image = IconThemeService.TryCreateFloatingImage(tone, shape, icon, displayPixels);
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
        var iconChanged = icon is not null && _icon != icon.Value;
        var shapeChanged = _shape != shape || iconChanged;
        _shape = shape;
        if (icon is not null)
        {
            _icon = icon.Value;
        }
        var size = Math.Round(BallSize * NmCompat.Clamp(scale, 0.7, 1.5), 1);
        var sizeChanged = Math.Abs(Width - size) > 0.01 || !IsInitialized;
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
        // Win7 下 WPF 半透明分层窗口会出现棋盘格 / 分块伪影，强制完全不透明。
        BallRoot.Opacity = OsCompat.IsWin7 ? 1.0 : NmCompat.Clamp(opacity, 0.0, 1.0);

        // 外形 / 图案 / 尺寸变化都要按新的目标物理像素重新解码图标，避免缩放后锯齿。
        // 图案变化即使窗口尚未初始化也要立刻生效，避免恢复旧设置时显示上一个图案。
        if (iconChanged || ((shapeChanged || sizeChanged) && IsInitialized))
        {
            var tone = _lastTone;
            SetIcon(tone, shape, _icon);
        }
    }

    private IconTone _lastTone = IconTone.Blue;

    private void OnBallMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.StylusDevice is not null)
        {
            return;
        }

        if (_dragging || _dragHwndCaptured)
        {
            EndBallDrag();
        }

        var hwnd = WindowInterop.GetHandle(this);
        if (hwnd == IntPtr.Zero)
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
        if (Mouse.Captured is not null)
        {
            Mouse.Capture(null);
        }
        NativeMethods.SetCapture(hwnd);
        _dragHwndCaptured = NativeMethods.GetCapture() == hwnd;
        if (!_dragHwndCaptured)
        {
            BallRoot.CaptureMouse();
        }
        e.Handled = true;
    }

    /// <summary>Win32 拖动增量：直接按屏幕物理位移更新窗口 DIP 坐标，无 WPF 状态门控。</summary>
    private void ApplyBallDragDelta()
    {
        if (_locked || !WindowInterop.TryGetCursorPosition(out var screenX, out var screenY))
        {
            return;
        }

        var dx = (screenX - _dragOriginScreenX) / _dragScale;
        var dy = (screenY - _dragOriginScreenY) / _dragScale;

        if (!_moved && Math.Abs(dx) + Math.Abs(dy) < 2)
        {
            return;
        }

        _moved = true;
        Left = _dragLeft + dx;
        Top = _dragTop + dy;
    }

    private void EndBallDrag(bool releaseCapture = true)
    {
        if (!_dragging && !_dragHwndCaptured)
        {
            return;
        }

        var hadHwndCapture = _dragHwndCaptured;
        _dragging = false;
        _dragHwndCaptured = false;
        if (Mouse.Captured is not null)
        {
            Mouse.Capture(null);
        }

        if (releaseCapture && hadHwndCapture)
        {
            NativeMethods.ReleaseCapture();
        }
    }

    /// <summary>全局鼠标钩子收到任意左键抬起时兜底复位拖拽。</summary>
    public void NotifyGlobalLeftButtonUp()
    {
        EndBallDrag();
    }

    private void OnBallMouseMove(object sender, MouseEventArgs e)
    {
        // 拖动已由 WndProc 的 WM_MOUSEMOVE 接管；仅 Win32 SetCapture 失效退回 WPF 捕获时兜底。
        if (_dragging && !_dragHwndCaptured && e.LeftButton == MouseButtonState.Pressed)
        {
            ApplyBallDragDelta();
            e.Handled = true;
        }
    }

    private void OnBallMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging && !_dragHwndCaptured)
        {
            return;
        }

        var wasMoved = _moved;
        EndBallDrag();
        e.Handled = true;

        if (!wasMoved)
        {
            OpenPadRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        SnapAndReport();
    }

    // ---- 触摸路径：显式处理 Touch 事件，不依赖触摸提升出的鼠标事件与系统光标 ----

    private void OnBallTouchDown(object sender, TouchEventArgs e)
    {
        // 上一次触摸若不完整（例如系统手势打断）先复位，避免状态残留。
        if (_touchDragging)
        {
            EndTouchDrag();
        }

        if (_dragging || _dragHwndCaptured)
        {
            EndBallDrag();
        }

        // 触摸点相对窗口的坐标会随窗口被拖动而反向偏移，必须优先用 WM_TOUCH 里的
        // 屏幕物理坐标；拿不到原始坐标时（例如被系统手势转换的触点）才回落到 PointToScreen。
        var rawId = _touchRaw.LatestId;
        if (!_touchRaw.TryGetPoint(rawId, out var originX, out var originY))
        {
            var point = PointToScreen(e.GetTouchPoint(this).Position);
            originX = point.X;
            originY = point.Y;
        }
        _touchRawId = rawId;
        _touchDragging = true;
        _touchMoved = false;
        _touchLongPressed = false;
        _touchDragId = e.TouchDevice.Id;
        _touchOriginX = originX;
        _touchOriginY = originY;
        _touchDragScale = WindowInterop.GetScaleFactorAt((int)originX, (int)originY);
        if (_touchDragScale <= 0)
        {
            _touchDragScale = 1;
        }
        _touchLeft = Left;
        _touchTop = Top;
        BallRoot.CaptureTouch(e.TouchDevice);
        StartTouchLongPressTimer();
        // 处理 TouchDown 可阻止 WPF 再提升为鼠标事件，避免与鼠标路径重复触发。
        e.Handled = true;
    }

    private void StartTouchLongPressTimer()
    {
        StopTouchLongPressTimer();
        var timer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(550),
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_touchDragging || _touchMoved || _touchLongPressed)
            {
                return;
            }

            // 原始触点已抬起（TouchUp 被系统手势吞掉）：不要误弹菜单。
            if (_touchRawId >= 0 && _touchRaw.LatestId < 0)
            {
                return;
            }

            // 长按不移动：弹出右键菜单，松手不再当作单击打开手写板。
            _touchLongPressed = true;
            ShowBallContextMenu(useMousePoint: false);
        };
        _touchLongPressTimer = timer;
        timer.Start();
    }

    private void StopTouchLongPressTimer()
    {
        var timer = _touchLongPressTimer;
        _touchLongPressTimer = null;
        timer?.Stop();
    }

    private void OnBallTouchMove(object sender, TouchEventArgs e)
    {
        if (!_touchDragging || e.TouchDevice.Id != _touchDragId)
        {
            return;
        }

        e.Handled = true;
        if (_locked || _touchLongPressed)
        {
            return;
        }

        if (!TryGetTouchScreenPoint(e, out var currentX, out var currentY))
        {
            return;
        }

        var dx = (currentX - _touchOriginX) / _touchDragScale;
        var dy = (currentY - _touchOriginY) / _touchDragScale;
        // 手指轻点会有 1~5 DIP 抖动：阈值放宽到 8，避免轻点被误判成拖动。
        if (!_touchMoved && Math.Abs(dx) + Math.Abs(dy) < 8)
        {
            return;
        }

        if (!_touchMoved)
        {
            _touchMoved = true;
            StopTouchLongPressTimer();
        }

        Left = _touchLeft + dx;
        Top = _touchTop + dy;
    }

    private bool TryGetTouchScreenPoint(TouchEventArgs e, out double x, out double y)
    {
        if (_touchRaw.TryGetPoint(_touchRawId, out x, out y))
        {
            return true;
        }

        // 没有原始 WM_TOUCH 数据（少数驱动的触点由 WPF 自行提升）时回落原路径。
        var point = PointToScreen(e.GetTouchPoint(this).Position);
        x = point.X;
        y = point.Y;
        return true;
    }

    private void OnBallTouchUp(object sender, TouchEventArgs e)
    {
        if (!_touchDragging || e.TouchDevice.Id != _touchDragId)
        {
            return;
        }

        e.Handled = true;
        var wasMoved = _touchMoved;
        var wasLongPressed = _touchLongPressed;
        if (wasMoved && !wasLongPressed && !_locked && _touchRaw.TryGetLastPoint(out var finalX, out var finalY))
        {
            // 抬起那一帧的触点坐标也用于最终定位，避免最后一次移动丢帧停在半路。
            Left = _touchLeft + ((finalX - _touchOriginX) / _touchDragScale);
            Top = _touchTop + ((finalY - _touchOriginY) / _touchDragScale);
        }

        EndTouchDrag();
        if (wasLongPressed)
        {
            return;
        }

        if (!wasMoved)
        {
            OpenPadRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        SnapAndReport();
    }

    private void EndTouchDrag()
    {
        StopTouchLongPressTimer();
        _touchDragging = false;
        _touchMoved = false;
        _touchLongPressed = false;
        _touchDragId = -1;
        _touchRawId = -1;
    }

    private void OnBallRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ShowBallContextMenu(useMousePoint: true);
    }

    /// <summary>弹出悬浮球右键菜单：鼠标右键跟随指针；触摸长按锚定在悬浮球下方。</summary>
    private void ShowBallContextMenu(bool useMousePoint)
    {
        // 每次弹出都重建菜单：把「点击弹出」「离焦关闭」两个开关的当前值即时反映到勾选项。
        CloseMenu();
        var menu = new ContextMenu
        {
            PlacementTarget = BallRoot,
            Placement = useMousePoint
                ? System.Windows.Controls.Primitives.PlacementMode.MousePoint
                : System.Windows.Controls.Primitives.PlacementMode.Bottom,
            // 必须保持 StaysOpen=true：无激活窗口下 StaysOpen=false 会在菜单项 MouseDown
            // 阶段就关闭 Popup，导致 MenuItem.Click 永不触发（表现为"右键菜单点击无效"）。
            // 点菜单外由全局鼠标钩子 + IsPointInMenu 精确关闭。
            StaysOpen = true,
        };

        menu.Items.Add(NewCheckItem("点击弹出", AutoPopupOnEditTextProvider?.Invoke() ?? false,
            value =>
            {
                CloseMenu();
                AutoPopupOnEditTextChanged?.Invoke(this, value);
            }));
        menu.Items.Add(NewCheckItem("离焦关闭", HideOnFocusLeaveProvider?.Invoke() ?? false,
            value =>
            {
                CloseMenu();
                HideOnFocusLeaveChanged?.Invoke(this, value);
            }));

        menu.Items.Add(new Separator());
        menu.Items.Add(NewMenuItem("功能设置(_S)", () =>
        {
            CloseMenu();
            SettingsRequested?.Invoke(this, EventArgs.Empty);
        }));
        menu.Items.Add(NewMenuItem("退出程序(_X)", () =>
        {
            CloseMenu();
            ExitRequested?.Invoke(this, EventArgs.Empty);
        }));

        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openMenu, menu))
            {
                _openMenu = null;
            }
        };
        _openMenu = menu;
        menu.IsOpen = true;
    }

    private ContextMenu? _openMenu;

    /// <summary>关闭当前悬浮球右键菜单（点菜单外 / 重新弹出时调用）。</summary>
    public void CloseMenu()
    {
        var menu = _openMenu;
        _openMenu = null;
        if (menu is not null && menu.IsOpen)
        {
            menu.IsOpen = false;
        }
    }

    /// <summary>右键菜单是否处于打开状态，供全局鼠标钩子判断"点菜单外"。</summary>
    public bool IsMenuOpen => _openMenu?.IsOpen == true;

    /// <summary>
    /// 点击的屏幕物理像素是否落在右键菜单内。
    /// 悬浮球是无激活窗口，Popup 不会因失焦自动关闭，需要全局钩子据此关闭菜单。
    /// 关键：WPF 的 ContextMenu 本身是 Popup 的 Child，不能从 ContextMenu 向下遍历找 Popup；
    /// 必须由 ContextMenu 自身的 PresentationSource 取得承载它的 Popup 窗口句柄。
    /// </summary>
    public bool IsPointInMenu(int screenX, int screenY)
    {
        var menu = _openMenu;
        if (menu is null || !menu.IsOpen)
        {
            return false;
        }

        // ContextMenu 挂在 Popup 的 HwndSource 中，GetWindowRect 与 WH_MOUSE_LL 同为物理像素。
        var hwnd = (PresentationSource.FromVisual(menu) as HwndSource)?.Handle ?? IntPtr.Zero;
        if (hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(hwnd, out var rect))
        {
            return screenX >= rect.Left && screenX <= rect.Right &&
                   screenY >= rect.Top && screenY <= rect.Bottom;
        }

        // 极少数情况下拿不到 HwndSource：按 DPI 把菜单 DIP 尺寸换算成物理像素兜底。
        var bounds = menu.PointToScreen(new Point(0, 0));
        var dip = VisualTreeHelper.GetDpi(menu).PixelsPerDip;
        return screenX >= bounds.X && screenX <= bounds.X + (menu.ActualWidth * dip) &&
               screenY >= bounds.Y && screenY <= bounds.Y + (menu.ActualHeight * dip);
    }

    private static MenuItem NewMenuItem(string header, Action onClick)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => onClick();
        return item;
    }

    private static MenuItem NewCheckItem(string header, bool isChecked, Action<bool> onToggle)
    {
        var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = isChecked };
        item.Click += (_, _) => onToggle(item.IsChecked);
        return item;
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
