using System;

namespace HandwritingIme.App.Interop;

/// <summary>
/// 触摸拖动窗口的统一状态（悬浮球 / 手写板共用），只做一件事：把触摸位移换算成窗口位置。
///
/// 为什么不能自己用触点坐标反推屏幕位置：Win7 上 WPF 的触摸来自平板笔管线（WISP），
/// 与 WM_TOUCH 互斥，窗口根本收不到 WM_TOUCH；而 WPF 给出的触点坐标以「窗口」为参考系，
/// 窗口一移动参考系就跟着移动，再用它去算窗口位移会形成正反馈——拖得越快飞得越远。
///
/// 这里的做法：触摸会驱动系统指针，<c>GetCursorPos</c> 给出的是与窗口无关的屏幕绝对坐标，
/// 与鼠标拖动共用同一坐标来源，天然没有反馈；只有当系统指针确实不跟随触摸时，
/// 才退回带阻尼的相对位移（每次只走剩余误差的一半，误差不会被放大）。
/// </summary>
internal struct TouchDragState
{
    // 指针离开按下位置超过该值（物理像素）即认定「系统指针跟随触摸」。
    private const double CursorProbePixels = 2;

    // 相对回退模式的阻尼系数：必须小于 1，窗口每次只走剩余误差的一半。
    private const double RelativeBlend = 0.5;

    private bool _active;
    private bool _cursorMode;
    private int _probeCursorX;
    private int _probeCursorY;
    private int _lastCursorX;
    private int _lastCursorY;
    private double _scale;
    private double _pendingDx;
    private double _pendingDy;
    private double _grabRelX;
    private double _grabRelY;

    /// <summary>本次手势是否已越过起手阈值、开始真实移动窗口。</summary>
    public bool Moved { get; private set; }

    /// <summary>记录按下时的窗口位置与触点相对窗口的坐标（仅用于起手阈值与相对回退）。</summary>
    public void Begin(double relX, double relY)
    {
        _active = true;
        Moved = false;
        _cursorMode = false;
        _pendingDx = 0;
        _pendingDy = 0;
        _grabRelX = relX;
        _grabRelY = relY;
        _scale = 1;
        _probeCursorX = 0;
        _probeCursorY = 0;
        _lastCursorX = 0;
        _lastCursorY = 0;
        if (WindowInterop.TryGetCursorPosition(out var x, out var y))
        {
            _probeCursorX = x;
            _probeCursorY = y;
            _lastCursorX = x;
            _lastCursorY = y;
            var scale = WindowInterop.GetScaleFactorAt(x, y);
            if (scale > 0)
            {
                _scale = scale;
            }
        }
    }

    /// <summary>
    /// 触摸移动时调用。返回 true 表示窗口应移动到 <paramref name="left"/> / <paramref name="top"/>。
    /// </summary>
    public bool TryMove(
        double relX,
        double relY,
        double currentLeft,
        double currentTop,
        double threshold,
        out double left,
        out double top)
    {
        left = currentLeft;
        top = currentTop;
        if (!_active)
        {
            return false;
        }

        if (!WindowInterop.TryGetCursorPosition(out var cx, out var cy))
        {
            return TryMoveRelative(relX, relY, currentLeft, currentTop, threshold, out left, out top);
        }

        if (!_cursorMode)
        {
            if (Math.Abs(cx - _probeCursorX) + Math.Abs(cy - _probeCursorY) <= CursorProbePixels)
            {
                // 指针没有动：触摸没有驱动系统指针，退回带阻尼的相对位移。
                return TryMoveRelative(relX, relY, currentLeft, currentTop, threshold, out left, out top);
            }

            // 指针开始跟随触摸：锁定指针模式。
            _cursorMode = true;
            _lastCursorX = cx;
            _lastCursorY = cy;
            if (Moved)
            {
                // 此前已按相对路径移动过窗口：触点相对坐标已经减去窗口位移，
                // 再用 relX - grabRelX 会重复计算，改为以当前指针为锚点、下一帧起 1:1 移动。
                return false;
            }

            // 窗口尚未移动：触点相对窗口坐标 + 窗口当前位置就是触点的屏幕位置，不会漂移，
            // 因此第一帧的位移可以完整补上，不会因为锚点跳变让窗口瞬移。
            _pendingDx = relX - _grabRelX;
            _pendingDy = relY - _grabRelY;
            if (!Moved && Math.Abs(_pendingDx) + Math.Abs(_pendingDy) < threshold)
            {
                return false;
            }

            Moved = true;
            left = currentLeft + _pendingDx;
            top = currentTop + _pendingDy;
            _pendingDx = 0;
            _pendingDy = 0;
            return true;
        }

        var dx = (cx - _lastCursorX) / _scale;
        var dy = (cy - _lastCursorY) / _scale;
        _lastCursorX = cx;
        _lastCursorY = cy;
        if (!Moved)
        {
            _pendingDx += dx;
            _pendingDy += dy;
            if (Math.Abs(_pendingDx) + Math.Abs(_pendingDy) < threshold)
            {
                return false;
            }

            Moved = true;
            left = currentLeft + _pendingDx;
            top = currentTop + _pendingDy;
            _pendingDx = 0;
            _pendingDy = 0;
            return true;
        }

        if (dx == 0 && dy == 0)
        {
            return false;
        }

        left = currentLeft + dx;
        top = currentTop + dy;
        return true;
    }

    /// <summary>抬手收尾：指针模式补上最后一帧位移；相对模式再收敛一步，保证落点贴合手指。</summary>
    public bool TryFinish(double relX, double relY, double currentLeft, double currentTop, out double left, out double top)
    {
        left = currentLeft;
        top = currentTop;
        if (!_active || !Moved)
        {
            return false;
        }

        if (_cursorMode)
        {
            if (!WindowInterop.TryGetCursorPosition(out var cx, out var cy))
            {
                return false;
            }

            var dx = (cx - _lastCursorX) / _scale;
            var dy = (cy - _lastCursorY) / _scale;
            _lastCursorX = cx;
            _lastCursorY = cy;
            if (dx == 0 && dy == 0)
            {
                return false;
            }

            left = currentLeft + dx;
            top = currentTop + dy;
            return true;
        }

        var ex = relX - _grabRelX;
        var ey = relY - _grabRelY;
        if (Math.Abs(ex) + Math.Abs(ey) <= 0.001)
        {
            return false;
        }

        left = currentLeft + ex;
        top = currentTop + ey;
        return true;
    }

    /// <summary>带阻尼的相对位移：误差不会被窗口移动放大，只会逐帧收敛到手指位置。</summary>
    private bool TryMoveRelative(
        double relX,
        double relY,
        double currentLeft,
        double currentTop,
        double threshold,
        out double left,
        out double top)
    {
        left = currentLeft;
        top = currentTop;
        var ex = relX - _grabRelX;
        var ey = relY - _grabRelY;
        if (!Moved && Math.Abs(ex) + Math.Abs(ey) < threshold)
        {
            return false;
        }

        Moved = true;
        left = currentLeft + ex * RelativeBlend;
        top = currentTop + ey * RelativeBlend;
        return true;
    }

    public void Reset()
    {
        _active = false;
        _cursorMode = false;
        Moved = false;
        _pendingDx = 0;
        _pendingDy = 0;
    }
}
