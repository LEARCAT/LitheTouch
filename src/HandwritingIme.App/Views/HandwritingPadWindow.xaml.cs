using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using HandwritingIme.App.Interop;
using HandwritingIme.App.Services;
using HandwritingIme.App.ViewModels;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Views;

/// <summary>
/// 悬浮手写板窗口。
/// 关键点：WS_EX_NOACTIVATE + ShowActivated=False + WM_MOUSEACTIVATE 返回 MA_NOACTIVATE，
/// 保证显示/点击时都不会抢走前台窗口的焦点，从而"上屏目标"仍然是呼出前的那个窗口。
/// </summary>
public partial class HandwritingPadWindow : Window
{
    private readonly PadViewModel _viewModel;
    private HwndSource? _source;
    private bool _allowClose;

    // 移动面板：只有顶部模式条可拖动（模式条隐藏时由面板空白处兜底），避免手写时误拖。
    private bool _dragging;
    private bool _dragMoved;
    private int _dragStartCursorX;
    private int _dragStartCursorY;
    private int _lastCursorX;
    private int _lastCursorY;
    private double _dragScale = 1;
    private bool _dragHwndCaptured;
    // 触摸拖动面板：窗口位移与鼠标一样以系统指针的绝对屏幕坐标为来源
    // （触点相对窗口坐标会随窗口移动而漂移，只用于起手判定与相对回退，见 TouchDragState）。
    private int _touchDragId = -1;
    private TouchDragState _touchDrag;
    private bool _prewarming;
    private UIElement? _touchDragCapture;
    private bool _syncingSize;
    private bool _resizingPanel;

    // 右下角缩放手柄的触摸路径：不依赖 WPF 把触摸提升为鼠标事件（提升后的 MouseUp
    // 可能被窗口级触摸处理吞掉，Thumb 收不到 DragCompleted，尺寸无法落盘、窗口位置也不会校正）。
    private int _resizeTouchId = -1;
    private TouchDevice? _resizeTouchDevice;
    private double _resizeTouchStartX;
    private double _resizeTouchStartY;
    private double _resizeStartWidth;
    private double _resizeStartHeight;

    // 符号分类栏：鼠标按住左右拖动横向滑动；触摸也走同一套横滑逻辑（窗口级接管，
    // 不依赖 WPF Panning，避免被按钮轻点拦截或 Panning 吞掉 TouchUp）。
    private bool _categoryDragging;
    private bool _categoryDragMoved;
    private double _categoryDragStartX;
    private double _categoryDragStartOffset;
    private bool _arrowsUpdatePending;
    private int? _categoryClickIndex;
    private int _categoryTouchId = -1;
    private double _categoryTouchStartX;
    private double _categoryTouchStartOffset;
    private bool _categoryTouchMoved;
    private int? _categoryTouchClickIndex;

    // 触摸轻点接管：NOACTIVATE 窗口的首点会被系统当作"激活意图"吞掉，IsManipulationEnabled
    // 容器又不会把触摸提升为鼠标 Click。这里在窗口级把"轻点"直接路由到按钮的命令 / Click，
    // 滑动手势（翻页、分类横滑）仍交给 Manipulation / Panning，避免点击与手势互相干扰。
    private int _activeTouchId = -1;
    private Point _activeTouchStart;
    private ButtonBase? _activeTouchButton;
    private long _activeTouchAt;
    private const double TouchTapThreshold = 14; // DIP
    // 触摸抬起被 Panning 吞掉时，超时后允许下一根手指重新接管，避免"要等一会"才能滑动。
    private const long TouchStateTimeoutMs = 250;

    // 快速点击的最短按下视觉时长：按下与抬起落在同一渲染帧时，Trigger 来不及出帧
    // 就复位，Win7 没有动画会完全看不到反馈。仅对短按补足，命令仍立即执行。
    private const long PressFeedbackMinMs = 70;
    private ButtonBase? _visualHoldButton;
    private DispatcherTimer? _visualHoldTimer;
    private long _mousePressAt;
    private ButtonBase? _mousePressButton;

    // 同一按钮动作的幂等保护：触摸 / 鼠标双通道或事件重入时，短窗口内只执行一次，
    // 避免数字 / 字母 / 符号重复上屏、语言键被连点两次而自动回退。
    private ButtonBase? _lastActionButton;
    private long _lastActionTicks;
    private const long DuplicateActionGuardMs = 80;

    public HandwritingPadWindow(PadViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

        InitializeComponent();
        DataContext = viewModel;
        VirtualKeyboardPanel.ViewModel = viewModel;

        SourceInitialized += OnSourceInitialized;
        LostTouchCapture += OnWindowLostTouchCapture;
        InkSurface.StrokeCollected += OnStrokeCollected;
        _viewModel.HideRequested += (_, _) => HidePad();

        // WPF 对 ShowActivated=False 的无边框透明窗口，Width / Height 的 OneWay 绑定在
        // 窗口显示后偶发不刷新（模式切换后仍停在旧高度，右下角改尺寸后宽度也不跟随）。
        // 这里订阅明确的尺寸变化事件，布局一变就同步窗口宽高，兜底保证贴合内容。
        _viewModel.HeightChanged += _ => SyncWindowSize();

        // 模式切换会改变窗口高度：尺寸变化后先强制校正窗口尺寸，再拉回当前显示器工作区，
        // 避免“切到键盘更矮的模式后下缘悬空在屏幕外”或被旧高度拉长。
        // 右下角拉伸期间由 ResizePanel → HeightChanged 同步尺寸，跳过这里的二次校正，
        // 避免 KeepOnScreen 与用户拖拽方向相反造成窗口抖动。
        SizeChanged += (_, _) =>
        {
            if (_resizingPanel || _prewarming)
            {
                return;
            }

            SyncWindowSize();
            KeepOnScreen();
        };

        // 符号分类切换时把选中的分类滚到可见区域（分类多、需要横向滑动时尤其重要）。
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Loaded += (_, _) =>
        {
            SyncWindowSize();
            ScrollSelectedSymbolCategoryIntoView();
        };
        SyncWindowSize();
    }

    /// <summary>
    /// 按当前设置强制校正窗口宽高。以窗口实际 Width/Height 与目标值比对，
    /// 而不是依赖 ViewModel 的变更通知去重：启动阶段 ApplySettings 先于窗口创建，
    /// 绑定若在 HWND 预创建 / ShowWindow 时失效，窗口会停在旧高度（例如设置 320
    /// 却显示 753，键盘下方出现大片空白），这里保证最终一定回到设置值。
    /// </summary>
    private void SyncWindowSize()
    {
        // Width/Height 赋值会反向触发 SizeChanged，这里阻止重入；
        // 阈值 0.5 保证一次收敛，不会无限嵌套。
        if (_syncingSize)
        {
            return;
        }

        var width = _viewModel.PadWidth;
        var height = _viewModel.TotalHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        _syncingSize = true;
        try
        {
            if (double.IsNaN(Width) || Math.Abs(Width - width) > 0.5)
            {
                Width = width;
            }

            if (double.IsNaN(Height) || Math.Abs(Height - height) > 0.5)
            {
                Height = height;
            }
        }
        finally
        {
            _syncingSize = false;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PadViewModel.SymbolPageIndex))
        {
            ScrollSelectedSymbolCategoryIntoView();
        }
        else if (e.PropertyName == nameof(PadViewModel.IsSymbolsFace))
        {
            // 切进/切出符号面板后布局才定，稍后再算箭头可用态（同一帧多次变更只排一次）。
            ScheduleSymbolCategoryArrowsUpdate();
            if (_viewModel.IsSymbolsFace)
            {
                // 符号面板首次展开时窗口高度会变化，Win7 分层窗口首帧可能残留上一帧的分块
                // 伪影（表现为符号键是一排方块）；布局完成后强制重绘一次即可恢复实际符号。
                Dispatcher.BeginInvoke(new Action(RefreshKeyboardVisual), DispatcherPriority.Loaded);
            }
        }
    }

    /// <summary>把当前选中的符号分类滚动到横向可见区域。</summary>
    private void ScrollSelectedSymbolCategoryIntoView()
    {
        var index = _viewModel.SymbolPageIndex;
        var container = SymbolCategoryItems.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
        container?.BringIntoView(new Rect(0, 0, container.ActualWidth, container.ActualHeight));
        UpdateSymbolCategoryArrows();
    }

    /// <summary>同一 UI 帧内多次请求只排队一次，避免布局变更风暴堆积回调。</summary>
    private void ScheduleSymbolCategoryArrowsUpdate()
    {
        if (_arrowsUpdatePending)
        {
            return;
        }

        _arrowsUpdatePending = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _arrowsUpdatePending = false;
            UpdateSymbolCategoryArrows();
        }));
    }

    /// <summary>分类栏的鼠标滚轮改为横向滚动（ScrollViewer 默认只吃垂直滚轮）。</summary>
    private void OnSymbolCategoryMouseWheel(object sender, MouseWheelEventArgs e)
    {
        SymbolCategoryScroller.ScrollToHorizontalOffset(
            SymbolCategoryScroller.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    /// <summary>
    /// 分类栏鼠标按下：把鼠标捕获到 ScrollViewer（否则子 Button 抢走捕获，窗口收不到移动），
    /// 记录起点与当前偏移；同时记下按下的分类，松开未拖动时手动触发点击。
    /// </summary>
    private void OnSymbolCategoryDragStart(object sender, MouseButtonEventArgs e)
    {
        // 不再用 ScrollableWidth <= 1 提前返回：点过符号键后上一屏布局可能处于瞬态、
        // ScrollableWidth 短暂为 0，会让紧接的横滑"没反应、要等一会"。这里只认鼠标左键，
        // 真正能否滚动交给 ScrollToHorizontalOffset 自行夹取，拖动始终可用。
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        _categoryDragging = true;
        _categoryDragMoved = false;
        _categoryDragStartX = e.GetPosition(SymbolCategoryScroller).X;
        _categoryDragStartOffset = SymbolCategoryScroller.HorizontalOffset;
        // 鼠标捕获后 MouseUp 的 OriginalSource 会变成 ScrollViewer，不能用它反查分类；
        // 这里在按下时按坐标命中分类项，点击 / 拖动都在抬起时统一处理。
        _categoryClickIndex = CategoryIndexAt(e.GetPosition(SymbolCategoryScroller).X);
        SymbolCategoryScroller.CaptureMouse();
        e.Handled = true;
    }

    /// <summary>按分类栏内的横坐标找到命中的分类索引。</summary>
    private int? CategoryIndexAt(double viewportX)
    {
        // 容器坐标是内容坐标（含已滚动距离），这里统一换算到同一坐标系。
        var x = viewportX + SymbolCategoryScroller.HorizontalOffset;
        for (var i = 0; i < SymbolCategoryItems.Items.Count; i++)
        {
            if (SymbolCategoryItems.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container)
            {
                continue;
            }

            var left = VisualTreeHelper.GetOffset(container).X;
            if (x >= left && x <= left + container.ActualWidth)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>分类栏抬起：拖动则切一组，纯点击则选中命中的分类。</summary>
    private void OnSymbolCategoryDragEnd(object sender, MouseButtonEventArgs e)
    {
        if (!_categoryDragging)
        {
            return;
        }

        _categoryDragging = false;
        if (SymbolCategoryScroller.IsMouseCaptured)
        {
            SymbolCategoryScroller.ReleaseMouseCapture();
        }

        if (_categoryDragMoved)
        {
            // 拖动分类栏只滚动视图，不切换分类；分类只能点选（用户要求）。
            _categoryDragMoved = false;
            _categoryClickIndex = null;
        }
        else if (_categoryClickIndex is int idx)
        {
            _viewModel?.SelectSymbolCategoryCommand.Execute(idx);
            _categoryClickIndex = null;
        }

        e.Handled = true;
    }

    /// <summary>
    /// 分类栏鼠标移动（窗口级统一处理，避免与面板拖动 / 按钮捕获冲突）：
    /// 横向距离超过阈值即滚动分类栏；拖动中吞掉事件，既不误触分类点击，也不误拖面板。
    /// </summary>
    private bool UpdateSymbolCategoryDrag(MouseEventArgs e)
    {
        if (!_categoryDragging || e.LeftButton != MouseButtonState.Pressed)
        {
            return false;
        }

        var delta = e.GetPosition(SymbolCategoryScroller).X - _categoryDragStartX;
        if (!_categoryDragMoved)
        {
            if (Math.Abs(delta) < 5)
            {
                return false;
            }

            _categoryDragMoved = true;
        }

        SymbolCategoryScroller.ScrollToHorizontalOffset(_categoryDragStartOffset - delta);
        e.Handled = true;
        return true;
    }

    /// <summary>点左箭头：选中上一组分类。</summary>
    private void OnSymbolCategoryPrev(object sender, RoutedEventArgs e) => StepSymbolCategory(-1);

    /// <summary>点右箭头：选中下一组分类。</summary>
    private void OnSymbolCategoryNext(object sender, RoutedEventArgs e) => StepSymbolCategory(1);

    /// <summary>左右箭头 / 滑动都按「一组」步进，并让选中项自动滚到可见区域。</summary>
    private void StepSymbolCategory(int delta)
    {
        var count = _viewModel?.SymbolCategories.Count ?? 0;
        var current = _viewModel?.SymbolPageIndex ?? 0;
        var next = NmCompat.Clamp(current + delta, 0, Math.Max(0, count - 1));
        if (next == current || _viewModel is null)
        {
            return;
        }

        _viewModel.SelectSymbolCategoryCommand.Execute(next);
    }

    /// <summary>滚动位置变化时更新两端箭头可用态（到第一组 / 最后一组置灰）。</summary>
    private void OnSymbolCategoryScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        UpdateSymbolCategoryArrows();
    }

    private void UpdateSymbolCategoryArrows()
    {
        var count = _viewModel?.SymbolCategories.Count ?? 0;
        var index = _viewModel?.SymbolPageIndex ?? 0;
        SymbolCategoryLeftArrow.IsEnabled = index > 0;
        SymbolCategoryRightArrow.IsEnabled = index < count - 1;
    }

    /// <summary>真正允许关闭（退出应用时调用）。</summary>
    public void AllowClose()
    {
        _allowClose = true;
    }

    /// <summary>设置窗口打开期间由 App 置位：此时 ShowPad 不再把自己重新顶到最上层。</summary>
    public bool SuppressTopmost { get; set; }

    /// <summary>
    /// 显示手写板。positionNearCursor=true（"显示在点击位置"开关打开）时，
    /// 每次显示都重新定位到光标 / 点击位置附近（不抢焦点）——即"一直跟随"。
    /// 关闭时不重新定位，保留用户手动拖动后的位置。
    /// </summary>
    public void ShowPad(bool positionNearCursor = true)
    {
        SyncWindowSize();
        if (positionNearCursor && WindowInterop.TryGetCursorPosition(out var cx, out var cy))
        {
            PlaceAtScreenPoint(cx, cy);
        }

        if (!IsVisible)
        {
            Show();
        }

        KeepOnScreen();
        if (!SuppressTopmost)
        {
            WindowInterop.BringToTopWithoutActivation(this);
        }
        _viewModel.OnPadShown();
    }

    /// <summary>
    /// 显示在指定屏幕坐标（物理像素）附近。面板已显示时点击了另一个输入框，
    /// 用这个方法把手写板重新定位到新点击处，实现"一直跟随点击位置"。
    /// </summary>
    public void ShowPadAt(int screenX, int screenY)
    {
        SyncWindowSize();
        PlaceAtScreenPoint(screenX, screenY);
        if (!IsVisible)
        {
            Show();
        }

        KeepOnScreen();
        if (!SuppressTopmost)
        {
            WindowInterop.BringToTopWithoutActivation(this);
        }
        _viewModel.OnPadShown();
    }

    /// <summary>
    /// 空闲时在屏幕外把窗口显示一帧再隐藏，提前完成整棵面板树的布局与分层窗口首次合成。
    /// WPF 首次 Show 的这部分冷启动开销实测约 130~170ms，会直接叠在「点悬浮球弹板」上。
    /// 不调用 OnPadShown、不改变最终位置与可见状态；仅在窗口当前未显示时执行。
    /// </summary>
    public void PrewarmVisual()
    {
        if (_prewarming || IsVisible)
        {
            return;
        }

        var left = Left;
        var top = Top;
        _prewarming = true;
        try
        {
            // 完全移到虚拟屏幕外再显示，保证真实走完布局与分层窗口首次合成，又不会闪现。
            Left = SystemParameters.VirtualScreenLeft - 4000;
            Top = SystemParameters.VirtualScreenTop - 4000;
            Show();
            UpdateLayout();
        }
        catch (Exception ex)
        {
            CrashHandler.Report("预热手写板显示失败", ex, showWindow: false);
        }
        finally
        {
            Hide();
            Left = left;
            Top = top;
            _prewarming = false;
        }
    }

    public void HidePad()
    {
        EndTouchResize();
        EndDrag();
        InkSurface.CancelCurrentStroke();
        _viewModel.OnPadHidden();

        if (IsVisible)
        {
            Hide();
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        // 启动时 EnsureHandle 预创建 HWND，此刻 PresentationSource.FromVisual 可能仍为 null；
        // 必须由 HWND 反查 HwndSource，否则消息钩子挂不上，Win32 拖动 / 捕获处理全部失效。
        var handle = WindowInterop.GetHandle(this);
        _source = handle != IntPtr.Zero ? HwndSource.FromHwnd(handle) : null;
        _source?.AddHook(WndProc);

        // 必须等 HWND 创建后追加扩展样式。
        WindowInterop.ApplyNonActivatingStyles(this);
        SyncWindowSize();
    }

    /// <summary>切换键盘面（尤其进入符号面板）后强制整块重绘一次，避免 Win7 分层窗口首帧残留分块伪影。</summary>
    public void RefreshKeyboardVisual()
    {
        VirtualKeyboardPanel.InvalidateMeasure();
        VirtualKeyboardPanel.InvalidateVisual();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WmMouseActivate)
        {
            // 鼠标点击不激活窗口。
            handled = true;
            return new IntPtr(NativeMethods.MaNoActivate);
        }

        // 拖动走 Win32 SetCapture：窗口级直接收 WM_MOUSEMOVE / WM_LBUTTONUP，
        // 不走 WPF 命中测试与提升鼠标事件，既跟手又保证拖出窗口松手不会卡住捕获。
        if (msg == NativeMethods.WmMouseMove && _dragging)
        {
            ApplyDragDelta();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == NativeMethods.WmLButtonUp && _dragging)
        {
            EndDrag();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == NativeMethods.WmCaptureChanged && _dragHwndCaptured)
        {
            EndDrag(releaseCapture: false);
            handled = true;
            return IntPtr.Zero;
        }

        return IntPtr.Zero;
    }

    private void OnStrokeCollected(object? sender, InkStroke stroke)
    {
        _viewModel.AddStroke(stroke);
    }

    /// <summary>
    /// 右下角拖拽：同时改版面宽高。宽度决定键盘键宽 / 键高（按键自动匹配面板），
    /// 高度决定手写画布大小；两者都写回设置。
    /// </summary>
    private void OnResizeGripDragStarted(object sender, DragStartedEventArgs e)
    {
        // 拖动期间键盘随宽度 / 高度变化实时重排（每帧合并一次重建）。
        _resizingPanel = true;
    }

    private void OnResizeGripDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (DataContext is not ViewModels.PadViewModel viewModel)
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        var dx = dpi.DpiScaleX > 0 ? e.HorizontalChange : 0;
        var dy = dpi.DpiScaleY > 0 ? e.VerticalChange : 0;
        // 拖动中只更新尺寸、不落盘（persist:false）；磁盘写入推迟到 DragCompleted。
        viewModel.ResizePanel(viewModel.PadWidth + dx, viewModel.PadHeight + dy, persist: false);
    }

    private void OnResizeGripDragCompleted(object sender, DragCompletedEventArgs e)
    {
        // 松手后校正窗口尺寸与工作区位置，并只写一次 settings.json。
        CompletePanelResize();
    }

    /// <summary>鼠标 / 触摸两条缩放路径共用的收尾：校正位置并落盘尺寸。</summary>
    private void CompletePanelResize()
    {
        _resizingPanel = false;
        SyncWindowSize();
        KeepOnScreen();
        if (DataContext is ViewModels.PadViewModel viewModel)
        {
            viewModel.PersistPanelSize();
        }
    }

    /// <summary>触摸命中右下角缩放手柄时接管，走与鼠标 DragDelta 相同的尺寸更新。</summary>
    private bool TryBeginResizeTouch(TouchEventArgs e)
    {
        if (_resizeTouchId != -1 || _resizingPanel || DataContext is not ViewModels.PadViewModel viewModel)
        {
            return false;
        }

        var source = e.OriginalSource as DependencyObject;
        if (source is null || !IsDescendantOf(source, ResizeGrip))
        {
            return false;
        }

        var point = e.GetTouchPoint(this).Position;
        _resizeTouchId = e.TouchDevice.Id;
        _resizeTouchDevice = e.TouchDevice;
        _resizeTouchStartX = point.X;
        _resizeTouchStartY = point.Y;
        _resizeStartWidth = viewModel.PadWidth;
        _resizeStartHeight = viewModel.PadHeight;
        _resizingPanel = true;
        CaptureTouch(e.TouchDevice);
        (Application.Current as App)?.BeginPadInteraction();
        e.Handled = true;
        return true;
    }

    private void ApplyTouchResize(TouchEventArgs e)
    {
        if (DataContext is not ViewModels.PadViewModel viewModel)
        {
            return;
        }

        var point = e.GetTouchPoint(this).Position;
        viewModel.ResizePanel(
            _resizeStartWidth + (point.X - _resizeTouchStartX),
            _resizeStartHeight + (point.Y - _resizeTouchStartY),
            persist: false);
    }

    private void EndTouchResize()
    {
        if (_resizeTouchId == -1)
        {
            return;
        }

        var device = _resizeTouchDevice;
        _resizeTouchId = -1;
        _resizeTouchDevice = null;
        if (device is not null)
        {
            ReleaseTouchCapture(device);
        }

        (Application.Current as App)?.EndPadInteraction();
        CompletePanelResize();
    }

    private void OnWindowLostTouchCapture(object sender, TouchEventArgs e)
    {
        if (_resizeTouchId != -1 && e.TouchDevice.Id == _resizeTouchId)
        {
            EndTouchResize();
        }
    }

    /// <summary>
    /// 触摸按下：记录触点起点与命中的按钮，供抬起时判定"轻点"。
    /// 不处理 e.Handled，画布书写与其它手势仍照常进行。
    /// </summary>
    private void OnWindowTouchDown(object sender, TouchEventArgs e)
    {
        // 右下角缩放手柄优先：独立驱动尺寸，不参与按钮轻点与面板拖动。
        if (TryBeginResizeTouch(e))
        {
            return;
        }

        // 符号分类栏优先：触摸横滑 / 轻点分类单独处理，不进入按钮轻点与面板拖动。
        if (TryBeginSymbolCategoryTouch(e))
        {
            return;
        }

        // 只跟踪第一根手指；多指交给 Manipulation（缩放 / 翻页）处理。
        // 若上一根手指的 TouchUp 被 ScrollViewer 的 Panning 吞掉，状态会卡住，
        // 导致后续横滑 / 轻点"没反应、要等一会"。超时则直接让新手指接管。
        if (_activeTouchId != -1
            && NmCompat.TickCount64 - _activeTouchAt < TouchStateTimeoutMs)
        {
            return;
        }

        if (_activeTouchId != -1)
        {
            // 复位上一段卡住的状态（含可能未到期的短按补足计时器），避免交互锁计数失衡。
            ReleasePressVisual(_activeTouchButton, _activeTouchAt, ensureVisible: false);
            (Application.Current as App)?.EndPadInteraction();
        }

        _activeTouchId = e.TouchDevice.Id;
        _activeTouchAt = NmCompat.TickCount64;
        _activeTouchStart = e.GetTouchPoint(this).Position;
        _activeTouchButton = FindButtonAncestor(e.OriginalSource as DependencyObject);
        // 命中按钮时必须在此处标记已处理：WPF 的「触摸提升为鼠标事件」由 TouchDown
        // 是否处理决定，仅在处理 TouchUp 时标记 Handled 不足以阻止提升的 MouseUp/Click。
        // 若任其提升，同一次轻点会先由 PreviewTouchUp 触发按钮动作、再被提升的 Click
        // 触发一次，造成数字 / 字母 / 符号重复上屏，以及语言键被连点两次而自动回退。
        // 画布 / 空白处没有按钮祖先，不放行 Handled，手写与滑动手势照常进行。
        if (_activeTouchButton is not null)
        {
            e.Handled = true;
        }

        // 触摸不提升为鼠标事件，Button.IsPressed 不置位；手动驱动键帽按下反馈。
        SetTouchPressed(_activeTouchButton, true);
        (Application.Current as App)?.BeginPadInteraction();
    }

    /// <summary>
    /// 触摸抬起：位移很小的"轻点"直接触发按钮动作，等价于鼠标单击。
    /// 触摸事件被标记已处理后不会提升为鼠标事件，避免同一次触摸上屏两次。
    /// </summary>
    private void OnWindowTouchUp(object sender, TouchEventArgs e)
    {
        // 右下角缩放手柄触摸抬起：恢复键盘重排并保存尺寸。
        if (_resizeTouchId != -1 && e.TouchDevice.Id == _resizeTouchId)
        {
            e.Handled = true;
            EndTouchResize();
            return;
        }

        // 符号分类栏触摸抬起：拖动则只结束滚动，轻点则选中按下的分类。
        if (_categoryTouchId != -1 && e.TouchDevice.Id == _categoryTouchId)
        {
            e.Handled = true;
            var categoryMoved = _categoryTouchMoved;
            var categoryIndex = _categoryTouchClickIndex;
            _categoryTouchId = -1;
            _categoryTouchMoved = false;
            _categoryTouchClickIndex = null;
            if (!categoryMoved && categoryIndex is int idx)
            {
                _viewModel?.SelectSymbolCategoryCommand.Execute(idx);
            }

            return;
        }

        // 触摸拖动面板：结束拖动并复位触摸状态，不当作按钮轻点。
        if (_touchDragId != -1 && e.TouchDevice.Id == _touchDragId)
        {
            e.Handled = true;
            if (_touchDrag.Moved)
            {
                FinishTouchDrag(e);
            }

            EndTouchDrag();
            if (e.TouchDevice.Id == _activeTouchId)
            {
                _activeTouchId = -1;
                _activeTouchButton = null;
                ReleasePressVisual(null, _activeTouchAt, ensureVisible: false);
                (Application.Current as App)?.EndPadInteraction();
            }

            return;
        }

        if (e.TouchDevice.Id != _activeTouchId)
        {
            return;
        }

        // 先标记已处理再分发动作，避免同一次触摸有任何提升鼠标事件漏出。
        e.Handled = true;

        var button = _activeTouchButton;
        var start = _activeTouchStart;
        var pressedAt = _activeTouchAt;
        _activeTouchId = -1;
        _activeTouchButton = null;
        // 交互锁与命令立即释放/执行，不拖慢输入；只对过快点击补足按下态可见时长。
        (Application.Current as App)?.EndPadInteraction();
        ReleasePressVisual(button, pressedAt, ensureVisible: true);

        var end = e.GetTouchPoint(this).Position;
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var moved = (dx * dx + dy * dy) > TouchTapThreshold * TouchTapThreshold;

        if (button is null || !button.IsEnabled)
        {
            return;
        }

        // 位移超过阈值视为滑动，不触发点击。
        if (moved)
        {
            return;
        }

        InvokeButtonClick(button);
    }

    /// <summary>触摸拖动面板：按触点屏幕位移更新窗口位置。</summary>
    private void OnWindowTouchMove(object sender, TouchEventArgs e)
    {
        if (_resizeTouchId != -1 && e.TouchDevice.Id == _resizeTouchId)
        {
            e.Handled = true;
            ApplyTouchResize(e);
            return;
        }

        if (_categoryTouchId != -1 && e.TouchDevice.Id == _categoryTouchId)
        {
            e.Handled = true;
            var delta = e.GetTouchPoint(SymbolCategoryScroller).Position.X - _categoryTouchStartX;
            if (!_categoryTouchMoved)
            {
                if (Math.Abs(delta) < 6)
                {
                    return;
                }

                _categoryTouchMoved = true;
            }

            SymbolCategoryScroller.ScrollToHorizontalOffset(_categoryTouchStartOffset - delta);
            return;
        }

        if (_touchDragId == -1 || e.TouchDevice.Id != _touchDragId)
        {
            return;
        }

        e.Handled = true;
        ApplyTouchDragDelta(e);
    }

    /// <summary>触摸命中符号分类栏时接管：记录横滑起点与按下的分类，抬手统一判定轻点 / 横滑。</summary>
    private bool TryBeginSymbolCategoryTouch(TouchEventArgs e)
    {
        if (_viewModel is null || !_viewModel.IsSymbolsFace || !SymbolCategoryScroller.IsVisible)
        {
            return false;
        }

        var source = e.OriginalSource as DependencyObject;
        if (source is null || !IsDescendantOf(source, SymbolCategoryScroller))
        {
            return false;
        }

        // 上一根手指若丢失了抬起事件，直接被本次触摸顶替。
        _categoryTouchId = e.TouchDevice.Id;
        _categoryTouchStartX = e.GetTouchPoint(SymbolCategoryScroller).Position.X;
        _categoryTouchStartOffset = SymbolCategoryScroller.HorizontalOffset;
        _categoryTouchMoved = false;
        _categoryTouchClickIndex = CategoryIndexAt(_categoryTouchStartX);
        e.Handled = true;
        return true;
    }

    private static bool IsDescendantOf(DependencyObject element, DependencyObject ancestor)
    {
        DependencyObject? cursor = element;
        while (cursor is not null)
        {
            if (ReferenceEquals(cursor, ancestor))
            {
                return true;
            }

            cursor = SafeGetParent(cursor);
        }

        return false;
    }

    private void OnPanelTouchDown(object sender, TouchEventArgs e)
    {
        // 模式条可见时只允许顶栏拖动，避免手写 / 触摸候选时误拖面板。
        if (_viewModel.ShowsModeBar)
        {
            return;
        }

        TryBeginTouchDrag(sender, e, requireBlankSurface: true);
    }

    private void OnDragHandleTouchDown(object sender, TouchEventArgs e)
        => TryBeginTouchDrag(sender, e, requireBlankSurface: false);

    private void TryBeginTouchDrag(object sender, TouchEventArgs e, bool requireBlankSurface)
    {
        if (e.Handled || _touchDragId != -1)
        {
            return;
        }

        var source = e.OriginalSource as DependencyObject;
        // 按钮 / 候选格等交互控件由窗口级轻点处理，不拖动面板。
        if (FindButtonAncestor(source) is not null)
        {
            return;
        }

        // 面板空白处可拖，但不抢画布 / 滚动区 / 缩放把手的触摸。
        if (requireBlankSurface && (source is null || IsInsideInteractiveControl(source)))
        {
            return;
        }

        var rel = e.GetTouchPoint(this).Position;
        _touchDragId = e.TouchDevice.Id;
        _touchDrag.Begin(rel.X, rel.Y);

        _touchDragCapture = sender as UIElement;
        _touchDragCapture?.CaptureTouch(e.TouchDevice);
        // 处理 TouchDown 可阻止 WPF 再提升为鼠标事件，避免触摸走进 Win32 鼠标拖动路径。
        e.Handled = true;
    }

    /// <summary>触摸拖动：窗口位移按系统指针计算（与鼠标同一绝对坐标来源），相对坐标只用于起手判定与回退。</summary>
    private void ApplyTouchDragDelta(TouchEventArgs e)
    {
        var rel = e.GetTouchPoint(this).Position;
        // 起手 6 DIP 内视为手指抖动，不移动窗口。
        if (_touchDrag.TryMove(rel.X, rel.Y, Left, Top, 6, out var left, out var top))
        {
            Left = left;
            Top = top;
        }
    }

    /// <summary>抬手收尾：补上最后一帧位移，避免最后一次移动丢帧停在半路。</summary>
    private void FinishTouchDrag(TouchEventArgs e)
    {
        var rel = e.GetTouchPoint(this).Position;
        if (_touchDrag.TryFinish(rel.X, rel.Y, Left, Top, out var left, out var top))
        {
            Left = left;
            Top = top;
        }
    }

    private void EndTouchDrag()
    {
        if (_touchDragId == -1)
        {
            return;
        }

        _touchDragId = -1;
        _touchDrag.Reset();
        _touchDragCapture = null;
    }

    /// <summary>触摸按下时给按钮设按下态，驱动键帽按下反馈（Win8+ 下沉动画 / Win7 即时加深色）。</summary>
    private static void SetTouchPressed(ButtonBase? button, bool pressed)
    {
        if (button is not null)
        {
            Controls.KeyCapAssist.SetIsTouchPressed(button, pressed);
        }
    }

    /// <summary>复位按钮的触摸按下态（含上一段卡住的手指）。</summary>
    private static void ClearTouchPressed(ButtonBase? button) => SetTouchPressed(button, false);

    /// <summary>
    /// 释放按下态，并保证快速点击至少有一帧可见的加深反馈。
    /// 命令在调用方已立即执行；长按（>= PressFeedbackMinMs）立即复位，不引入粘滞感。
    /// </summary>
    private void ReleasePressVisual(ButtonBase? button, long pressedAt, bool ensureVisible)
    {
        if (_visualHoldButton is not null)
        {
            Controls.KeyCapAssist.SetIsTouchPressed(_visualHoldButton, false);
            _visualHoldButton = null;
        }

        _visualHoldTimer?.Stop();
        _visualHoldTimer = null;

        if (button is null)
        {
            return;
        }

        var elapsed = NmCompat.TickCount64 - pressedAt;
        if (!ensureVisible || elapsed >= PressFeedbackMinMs)
        {
            ClearTouchPressed(button);
            return;
        }

        // 补足剩余可见时长：期间 IsPressed 已复位，由 IsTouchPressed 接管 PressOverlay。
        Controls.KeyCapAssist.SetIsTouchPressed(button, true);
        _visualHoldButton = button;
        var timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(Math.Max(1, PressFeedbackMinMs - elapsed))
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (ReferenceEquals(_visualHoldTimer, timer))
            {
                _visualHoldTimer = null;
                var target = _visualHoldButton;
                _visualHoldButton = null;
                ClearTouchPressed(target);
            }
        };
        _visualHoldTimer = timer;
        timer.Start();
    }

    /// <summary>
    /// 安全取父节点：VisualTreeHelper.GetParent 只接受 Visual / Visual3D，
    /// 遇到 Run / TextBlock 内联文本（ContentElement）会抛
    /// "'System.Windows.Documents.Run' is not a Visual or Visual3D"。
    /// 触点的 OriginalSource 在 Win7 上常落在文本节点上，故对非 Visual 走逻辑树兜底。
    /// </summary>
    private static DependencyObject? SafeGetParent(DependencyObject element)
        => element is Visual || element is System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(element)
            : LogicalTreeHelper.GetParent(element);

    /// <summary>从触点向上找最近的按钮；找不到（画布 / 空白处）返回 null。</summary>
    private static ButtonBase? FindButtonAncestor(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is ButtonBase button)
            {
                return button;
            }

            if (element is Window)
            {
                break;
            }

            element = SafeGetParent(element);
        }

        return null;
    }

    /// <summary>
    /// 触发按钮的既有动作：优先执行 Command（候选 / 模式 / 工具键），
    /// 否则引发 Click 事件（虚拟键盘按键在 Click 里读 Tag 处理）。复用原有逻辑，避免分叉。
    /// </summary>
    private void InvokeButtonClick(ButtonBase button)
    {
        var now = NmCompat.TickCount64;
        if (ReferenceEquals(_lastActionButton, button)
            && _lastActionTicks != 0
            && now - _lastActionTicks < DuplicateActionGuardMs)
        {
            return;
        }

        _lastActionButton = button;
        _lastActionTicks = now;

        var command = button.Command;
        if (command is not null && command.CanExecute(button.CommandParameter))
        {
            command.Execute(button.CommandParameter);
            return;
        }

        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
    }

    /// <summary>
    /// 设置窗口打开期间，点击写字板任意位置把它换到设置窗口之上。
    /// 写字板仍是 NOACTIVATE，不抢输入焦点；设置窗口再次点击时会换回上层。
    /// </summary>
    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // 触摸 / 触笔会被 WPF 提升为鼠标事件；按钮动作已由 PreviewTouchUp 统一触发。
        // 若提升来的 MouseDown 落在按钮上，吞掉它，避免按钮卡在按下态或重复执行。
        // 画布 / 边框空白处放行，保证触摸书写与拖动仍然可用。
        if (e.StylusDevice is not null && e.ChangedButton == MouseButton.Left)
        {
            var hit = VisualTreeHelper.HitTest(this, e.GetPosition(this))?.VisualHit as DependencyObject;
            if (FindButtonAncestor(hit) is not null)
            {
                e.Handled = true;
                return;
            }
        }

        // 真实鼠标点击：记录按下时刻与按钮，用于快速点击时补足按下态可见时长。
        if (e.StylusDevice is null && e.ChangedButton == MouseButton.Left)
        {
            var hit = VisualTreeHelper.HitTest(this, e.GetPosition(this))?.VisualHit as DependencyObject;
            _mousePressButton = FindButtonAncestor(hit);
            _mousePressAt = NmCompat.TickCount64;
        }

        if (e.ChangedButton == MouseButton.Left && SuppressTopmost)
        {
            (Application.Current as App)?.BringPadAboveSettings(this);
        }
    }

    /// <summary>真实鼠标抬起：快速点击时由 IsTouchPressed 接管 PressOverlay，补足一帧反馈。</summary>
    private void OnWindowPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        // 触摸提升来的 MouseUp 一律吞掉：按钮动作已由 PreviewTouchUp 统一分发，
        // 若让提升的 MouseUp 继续冒泡，Button.Click 会再执行一次造成重复上屏。
        // 手写笔迹由 StylusUp / InkCanvas 处理，不依赖提升的鼠标事件。
        if (e.StylusDevice is not null)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                e.Handled = true;
            }

            return;
        }

        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        var button = _mousePressButton;
        var pressedAt = _mousePressAt;
        _mousePressButton = null;
        if (button is not null)
        {
            ReleasePressVisual(button, pressedAt, ensureVisible: true);
        }
    }

    /// <summary>
    /// 模式条隐藏时的兜底拖动：仅此时允许按住面板边框 / 空白处整体拖动。
    /// 模式条可见时只接受顶栏发起的拖动，避免手写或点候选时误拖面板。
    /// </summary>
    private void OnPanelMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.ShowsModeBar || e.Handled || e.ChangedButton != MouseButton.Left || e.StylusDevice is not null)
        {
            return;
        }

        // 上一次拖拽若因异常残留，先彻底复位，避免再次点击画布被当成拖动。
        if (_dragging || _dragHwndCaptured)
        {
            EndDrag();
        }

        // 事件来自可交互控件（画布 / 按钮 / Thumb / 滚动条）时不拖动。
        if (e.OriginalSource is DependencyObject source && IsInsideInteractiveControl(source))
        {
            return;
        }

        // 右下角缩放把手区域：让位给 Thumb，不能被面板整体拖动抢走鼠标。
        if (WindowInterop.TryGetCursorPosition(out var gx, out var gy))
        {
            var grip = ResizeGrip.PointToScreen(new Point(0, 0));
            var dpi = VisualTreeHelper.GetDpi(this);
            var gripW = ResizeGrip.ActualWidth * dpi.DpiScaleX;
            var gripH = ResizeGrip.ActualHeight * dpi.DpiScaleY;
            if (gx >= grip.X && gx <= grip.X + gripW && gy >= grip.Y && gy <= grip.Y + gripH)
            {
                return;
            }
        }

        BeginDrag(sender, e);
    }

    private static bool IsInsideInteractiveControl(DependencyObject element)
    {
        DependencyObject? cursor = element;
        while (cursor is not null)
        {
            switch (cursor)
            {
                case System.Windows.Controls.Primitives.ButtonBase:
                case Thumb:
                case System.Windows.Controls.Primitives.ScrollBar:
                case System.Windows.Controls.ScrollViewer:
                case Controls.StrokeCanvas:
                case System.Windows.Controls.TextBox:
                case System.Windows.Controls.Slider:
                    return true;
            }

            if (ReferenceEquals(cursor, element) is false && cursor is System.Windows.Window)
            {
                break;
            }

            cursor = SafeGetParent(cursor);
        }

        return false;
    }

    /// <summary>模式条按下：只有空白处才拖动面板，按钮与文字页签仍按点击处理。</summary>
    private void OnDragHandleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || e.ChangedButton != MouseButton.Left || e.StylusDevice is not null)
        {
            return;
        }

        // 齿轮、模式页签、关闭等按钮 / 文字控件不发起拖动。
        if (FindButtonAncestor(e.OriginalSource as DependencyObject) is not null)
        {
            return;
        }

        BeginDrag(sender, e);
    }

    private void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        if (!WindowInterop.TryGetCursorPosition(out var x, out var y))
        {
            return;
        }

        var hwnd = WindowInterop.GetHandle(this);
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        _dragging = true;
        _dragMoved = false;
        _dragStartCursorX = x;
        _dragStartCursorY = y;
        _lastCursorX = x;
        _lastCursorY = y;
        // 起手时锁定当前显示器缩放，拖动跨帧不再逐帧 GetDpi / GetScaleFactor，
        // 避免高 DPI / 多显示器下换算抖动造成「不跟手」。
        _dragScale = WindowInterop.GetScaleFactorAt(x, y);
        if (_dragScale <= 0)
        {
            _dragScale = 1;
        }

        // 先清掉 WPF 内部捕获（子控件可能捕获了鼠标），再用 Win32 SetCapture 接管。
        // 这样即使拖到窗口外松手，也一定会收到 WM_LBUTTONUP 并释放状态。
        if (Mouse.Captured is not null)
        {
            Mouse.Capture(null);
        }
        _mousePressButton = null;
        NativeMethods.SetCapture(hwnd);
        // Win7 等平台上若 SetCapture 未生效（GetCapture 不等于本窗口），
        // 退回 WPF 捕获，确保拖拽仍可结束而不会卡住。
        _dragHwndCaptured = NativeMethods.GetCapture() == hwnd;
        if (!_dragHwndCaptured && sender is IInputElement element)
        {
            Mouse.Capture(element);
        }
        e.Handled = true;
    }

    /// <summary>Win32 拖动增量：直接按物理像素位移更新窗口 DIP 坐标，不经过 WPF 命中测试。</summary>
    private void ApplyDragDelta()
    {
        if (!WindowInterop.TryGetCursorPosition(out var x, out var y))
        {
            return;
        }

        // 起手 3 物理像素内视为误触，避免点按钮时面板轻微位移。
        if (!_dragMoved)
        {
            if (Math.Abs(x - _dragStartCursorX) + Math.Abs(y - _dragStartCursorY) < 3)
            {
                return;
            }

            _dragMoved = true;
        }

        Left += (x - _lastCursorX) / _dragScale;
        Top += (y - _lastCursorY) / _dragScale;
        _lastCursorX = x;
        _lastCursorY = y;
    }

    /// <summary>统一结束拖拽并释放 Win32 / WPF 捕获，幂等。</summary>
    private void EndDrag(bool releaseCapture = true)
    {
        if (!_dragging && !_dragHwndCaptured)
        {
            return;
        }

        var hadHwndCapture = _dragHwndCaptured;
        _dragging = false;
        _dragMoved = false;
        _dragHwndCaptured = false;
        _mousePressButton = null;
        if (Mouse.Captured is not null)
        {
            Mouse.Capture(null);
        }

        if (releaseCapture && hadHwndCapture)
        {
            // 仅释放本窗口持有的捕获，避免误释放其他窗口的 SetCapture；
            // ReleaseCapture 会紧接着投递 WM_CAPTURECHANGED，此时 _dragHwndCaptured
            // 已清零，钩子不会重入。
            NativeMethods.ReleaseCapture();
        }
    }

    /// <summary>全局鼠标钩子收到任意左键抬起时兜底复位拖拽，防止极端情况下状态残留。</summary>
    public void NotifyGlobalLeftButtonUp()
    {
        EndDrag();
        if (_categoryDragging)
        {
            _categoryDragging = false;
            _categoryDragMoved = false;
            _categoryClickIndex = null;
            if (SymbolCategoryScroller.IsMouseCaptured)
            {
                SymbolCategoryScroller.ReleaseMouseCapture();
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        // 符号分类栏拖动优先：命中后直接吞掉事件，避免同时拖动整个面板。
        // 面板整体拖动已交由 WndProc 的 WM_MOUSEMOVE 处理；
        // 仅当 Win32 SetCapture 失效退回 WPF 捕获时才在这里兜底位移。
        if (UpdateSymbolCategoryDrag(e))
        {
            return;
        }

        if (_dragging && !_dragHwndCaptured && e.LeftButton == MouseButtonState.Pressed)
        {
            ApplyDragDelta();
            e.Handled = true;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_dragging || _dragHwndCaptured)
        {
            EndDrag();
            e.Handled = true;
        }

        base.OnMouseLeftButtonUp(e);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_dragging)
        {
            EndDrag(releaseCapture: false);
        }

        if (_categoryDragging)
        {
            _categoryDragging = false;
            _categoryDragMoved = false;
        }

        base.OnLostMouseCapture(e);
    }

    private void PlaceAtScreenPoint(int cursorX, int cursorY)
    {
        var workAreaPixels = WindowInterop.GetWorkingAreaPixels(cursorX, cursorY);
        var scale = WindowInterop.GetScaleFactorAt(cursorX, cursorY);
        if (scale <= 0)
        {
            scale = 1;
        }

        var workAreaDip = new RectD(
            workAreaPixels.X / scale,
            workAreaPixels.Y / scale,
            workAreaPixels.Width / scale,
            workAreaPixels.Height / scale);

        var width = _viewModel.PadWidth;
        var height = _viewModel.TotalHeight;

        var location = PadPlacement.Compute(cursorX / scale, cursorY / scale, workAreaDip, width, height);
        Left = location.Left;
        Top = location.Top;
    }

    /// <summary>窗口尺寸变化（切换模式）后保证整块面板仍落在当前显示器工作区内。</summary>
    private void KeepOnScreen()
    {
        if (!IsVisible || _prewarming)
        {
            return;
        }

        var width = ActualWidth > 1 ? ActualWidth : _viewModel.PadWidth;
        var height = ActualHeight > 1 ? ActualHeight : _viewModel.TotalHeight;

        Point center;
        try
        {
            center = PointToScreen(new Point(width / 2, height / 2));
        }
        catch (InvalidOperationException)
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        if (dpi.DpiScaleX <= 0 || dpi.DpiScaleY <= 0)
        {
            return;
        }

        var workAreaPixels = WindowInterop.GetWorkingAreaPixels((int)center.X, (int)center.Y);
        var areaLeft = workAreaPixels.X / dpi.DpiScaleX;
        var areaTop = workAreaPixels.Y / dpi.DpiScaleY;
        var areaRight = (workAreaPixels.X + workAreaPixels.Width) / dpi.DpiScaleX;
        var areaBottom = (workAreaPixels.Y + workAreaPixels.Height) / dpi.DpiScaleY;

        var maxLeft = areaRight - width - 4;
        var maxTop = areaBottom - height - 4;
        var newLeft = Math.Max(areaLeft + 4, Math.Min(Left, maxLeft));
        var newTop = Math.Max(areaTop + 4, Math.Min(Top, maxTop));

        if (Math.Abs(newLeft - Left) > 0.5)
        {
            Left = newLeft;
        }

        if (Math.Abs(newTop - Top) > 0.5)
        {
            Top = newTop;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        EndDrag();
        if (!_allowClose)
        {
            e.Cancel = true;
            HidePad();
        }

        base.OnClosing(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled)
        {
            e.Handled = _viewModel.HandleKey(
                KeyInterop.VirtualKeyFromKey(e.Key),
                Keyboard.Modifiers.HasFlag(ModifierKeys.Control),
                Keyboard.Modifiers.HasFlag(ModifierKeys.Shift),
                Console.CapsLock);
        }
    }

    private void OnEditSpeechReview(object sender, RoutedEventArgs e)
    {
        var dialog = new SpeechReviewWindow(_viewModel.SpeechReviewText)
        {
            Owner = this,
        };

        if (dialog.ShowDialog() == true)
        {
            _viewModel.ApplyEditedSpeechReview(dialog.ResultText);
        }
    }
}
