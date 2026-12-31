using System;

namespace HandwritingIme.App.Interop;

/// <summary>
/// 屏幕坐标位移到窗口 Left/Top 的共享拖动状态。
/// 悬浮球与手写板都按「按下时的屏幕坐标 + 窗口起始位置」计算目标位置，
/// 不读取随窗口移动而漂移的窗口相对坐标；阈值内视为手指抖动，不移动窗口。
/// </summary>
internal struct ScreenDragState
{
    private double _originX;
    private double _originY;
    private double _startLeft;
    private double _startTop;
    private double _scale;

    /// <summary>本次手势是否已越过起手阈值、开始真实移动窗口。</summary>
    public bool Moved { get; private set; }

    public void Begin(double screenX, double screenY, double left, double top)
    {
        _originX = screenX;
        _originY = screenY;
        _startLeft = left;
        _startTop = top;
        _scale = WindowInterop.GetScaleFactorAt((int)screenX, (int)screenY);
        if (_scale <= 0)
        {
            _scale = 1;
        }

        Moved = false;
    }

    /// <summary>
    /// 按当前屏幕坐标计算窗口位置。未越过阈值时返回 false 且不改变 Moved；
    /// 一旦越过阈值，此后每次调用都返回 true（包括抬手收尾的最后一帧定位）。
    /// </summary>
    public bool TryMove(double screenX, double screenY, double threshold, out double left, out double top)
    {
        var dx = (screenX - _originX) / _scale;
        var dy = (screenY - _originY) / _scale;
        if (!Moved && Math.Abs(dx) + Math.Abs(dy) < threshold)
        {
            left = _startLeft;
            top = _startTop;
            return false;
        }

        Moved = true;
        left = _startLeft + dx;
        top = _startTop + dy;
        return true;
    }

    public void Reset()
    {
        Moved = false;
    }
}
