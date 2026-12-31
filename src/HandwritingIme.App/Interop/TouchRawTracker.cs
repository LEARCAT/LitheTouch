using System;
using System.Runtime.InteropServices;

namespace HandwritingIme.App.Interop;

/// <summary>
/// 从 WM_TOUCH 原始消息读取触点的屏幕物理坐标（TOUCHINPUT 以百分之一像素为单位）。
/// 触摸事件里的 <c>GetTouchPoint(this)</c> 是相对窗口的坐标：窗口一被拖动，这个坐标
/// 就跟着反向变化，再叠加 PointToScreen 会把手势位移算成"窗口位移 + 相对坐标位移"，
/// 快速拖动时形成正反馈导致悬浮球 / 面板乱飞。拖动统一改用这里的屏幕坐标，
/// 与鼠标路径的 GetCursorPos 一样独立于窗口位置。
/// 只读取消息数据、不标记 Handled，触摸句柄仍由 WPF 自己关闭。
/// 触点数量最多 16，使用定长数组存储并复用 GetTouchInputInfo 的输入缓冲，
/// 触摸高频回调时零分配；非 WM_TOUCH 消息直接返回，不做任何清理扫描。
/// </summary>
internal sealed class TouchRawTracker
{
    private const int MaxTouchPoints = 16;
    private const long PointExpiryMs = 2000;
    private const long LastPointExpiryMs = 500;

    private static readonly int TouchInputSize = Marshal.SizeOf(typeof(NativeMethods.TouchInput));

    private readonly Entry[] _points = new Entry[MaxTouchPoints];
    private readonly NativeMethods.TouchInput[] _buffer = new NativeMethods.TouchInput[MaxTouchPoints];
    private int _pointCount;
    private int _latestId = -1;
    private double _lastX;
    private double _lastY;
    private long _lastStamp;
    private bool _hasLast;
    private IntPtr _hwnd;
    private IntPtr _oldWndProc;
    private NativeMethods.WindowProc? _subclassProc;

    private struct Entry
    {
        public int Id;
        public double X;
        public double Y;
        public long Stamp;
    }

    /// <summary>是否已通过子类化窗口过程在 WPF 之前截获 WM_TOUCH。</summary>
    public bool Subclassed => _hwnd != IntPtr.Zero;

    /// <summary>
    /// 子类化窗口过程：WM_TOUCH 在 WPF 自己的输入处理（会读取并关闭触摸句柄）之前
    /// 到达这里，保证 GetTouchInputInfo 始终能读到原始屏幕坐标。
    /// 只观察消息、不改变返回值，其余消息原样交回 WPF 的窗口过程。
    /// </summary>
    public void Attach(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || _hwnd == hwnd)
        {
            return;
        }

        _subclassProc ??= SubclassProc;
        var old = NativeMethods.SetWindowLongPtr(
            hwnd,
            NativeMethods.GwlWndProc,
            Marshal.GetFunctionPointerForDelegate(_subclassProc));
        if (old == IntPtr.Zero)
        {
            return;
        }

        _hwnd = hwnd;
        _oldWndProc = old;
    }

    public void Detach()
    {
        if (_hwnd != IntPtr.Zero && _oldWndProc != IntPtr.Zero)
        {
            NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GwlWndProc, _oldWndProc);
        }

        _hwnd = IntPtr.Zero;
        _oldWndProc = IntPtr.Zero;
    }

    private IntPtr SubclassProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == NativeMethods.WmTouch)
        {
            TryHandleMessage(msg, wParam, lParam);
        }

        return NativeMethods.CallWindowProc(_oldWndProc, hwnd, msg, wParam, lParam);
    }

    /// <summary>在窗口消息钩子里调用；不是 WM_TOUCH 或读取失败时返回 false。</summary>
    public bool TryHandleMessage(int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg != NativeMethods.WmTouch || lParam == IntPtr.Zero || wParam == IntPtr.Zero)
        {
            return false;
        }

        var count = (int)(wParam.ToInt64() & 0xFFFF);
        if (count <= 0 || count > MaxTouchPoints)
        {
            return false;
        }

        if (!NativeMethods.GetTouchInputInfo(lParam, count, _buffer, TouchInputSize))
        {
            return false;
        }

        var now = NmCompat.TickCount64;
        for (var i = 0; i < count; i++)
        {
            var input = _buffer[i];
            var x = input.X / 100.0;
            var y = input.Y / 100.0;
            // 抬起消息里的坐标也记下来：触摸拖动收尾时用最后一刻的真实位置定位。
            _lastX = x;
            _lastY = y;
            _lastStamp = now;
            _hasLast = true;

            if ((input.DwFlags & NativeMethods.TouchEventFlagUp) != 0)
            {
                Remove(input.DwID);
                continue;
            }

            Upsert(input.DwID, x, y, now);
            _latestId = input.DwID;
        }

        Prune(now);
        return true;
    }

    /// <summary>最近一次 WM_TOUCH 里出现的触点坐标（含抬起那一帧），用于拖动收尾定位。</summary>
    public bool TryGetLastPoint(out double x, out double y)
    {
        if (_hasLast && NmCompat.TickCount64 - _lastStamp <= LastPointExpiryMs)
        {
            x = _lastX;
            y = _lastY;
            return true;
        }

        x = 0;
        y = 0;
        return false;
    }

    /// <summary>最近一次更新且仍在屏幕上的触点 id；没有活动触点返回 -1。</summary>
    public int LatestId
    {
        get
        {
            Prune(NmCompat.TickCount64);
            return _latestId;
        }
    }

    /// <summary>取指定触点的屏幕物理坐标；该触点已抬起/过期时回落到最近活动触点。</summary>
    public bool TryGetPoint(int id, out double x, out double y)
    {
        Prune(NmCompat.TickCount64);
        if (id >= 0 && TryFind(id, out x, out y))
        {
            return true;
        }

        if (_latestId >= 0 && TryFind(_latestId, out x, out y))
        {
            return true;
        }

        x = 0;
        y = 0;
        return false;
    }

    private bool TryFind(int id, out double x, out double y)
    {
        for (var i = 0; i < _pointCount; i++)
        {
            if (_points[i].Id == id)
            {
                x = _points[i].X;
                y = _points[i].Y;
                return true;
            }
        }

        x = 0;
        y = 0;
        return false;
    }

    private void Upsert(int id, double x, double y, long stamp)
    {
        for (var i = 0; i < _pointCount; i++)
        {
            if (_points[i].Id == id)
            {
                _points[i].X = x;
                _points[i].Y = y;
                _points[i].Stamp = stamp;
                return;
            }
        }

        if (_pointCount < MaxTouchPoints)
        {
            _points[_pointCount++] = new Entry { Id = id, X = x, Y = y, Stamp = stamp };
        }
    }

    private void Remove(int id)
    {
        for (var i = 0; i < _pointCount; i++)
        {
            if (_points[i].Id != id)
            {
                continue;
            }

            _points[i] = _points[--_pointCount];
            _points[_pointCount] = default;
            return;
        }
    }

    private void Prune(long now)
    {
        var i = 0;
        while (i < _pointCount)
        {
            if (now - _points[i].Stamp > PointExpiryMs)
            {
                _points[i] = _points[--_pointCount];
                _points[_pointCount] = default;
            }
            else
            {
                i++;
            }
        }

        if (_latestId >= 0 && !HasPoint(_latestId))
        {
            _latestId = -1;
            var newest = long.MinValue;
            for (var j = 0; j < _pointCount; j++)
            {
                if (_points[j].Stamp >= newest)
                {
                    newest = _points[j].Stamp;
                    _latestId = _points[j].Id;
                }
            }
        }
    }

    private bool HasPoint(int id)
    {
        for (var i = 0; i < _pointCount; i++)
        {
            if (_points[i].Id == id)
            {
                return true;
            }
        }

        return false;
    }
}
