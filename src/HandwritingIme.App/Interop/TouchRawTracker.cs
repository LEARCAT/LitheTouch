using System.Collections.Generic;
using System.Runtime.InteropServices;
using HandwritingIme.Core.Models;

namespace HandwritingIme.App.Interop;

/// <summary>
/// 从 WM_TOUCH 原始消息读取触点屏幕物理坐标（TOUCHINPUT 以百分之一像素为单位）。
/// 触摸事件里的 <c>GetTouchPoint(this)</c> 是相对窗口的坐标：窗口一被拖动，这个坐标
/// 就跟着反向变化，再叠加 PointToScreen 会把手势位移算成"窗口位移 + 相对坐标位移"，
/// 快速拖动时形成正反馈导致悬浮球 / 面板乱飞。拖动改用这里的屏幕坐标，
/// 与鼠标路径的 GetCursorPos 一样独立于窗口位置。
/// 只读取消息数据、不标记 Handled，触摸句柄仍由 WPF 自己关闭。
/// </summary>
internal sealed class TouchRawTracker
{
    private readonly Dictionary<int, Entry> _points = new();
    private int _lastId = -1;
    private double _lastX;
    private double _lastY;
    private long _lastStamp;
    private bool _hasLast;

    private struct Entry
    {
        public Entry(double x, double y, long stamp)
        {
            X = x;
            Y = y;
            Stamp = stamp;
        }

        public double X;
        public double Y;
        public long Stamp;
    }

    /// <summary>在窗口消息钩子里调用；不是 WM_TOUCH 或读取失败时返回 false。</summary>
    public bool TryHandleMessage(int msg, System.IntPtr wParam, System.IntPtr lParam)
    {
        if (msg != NativeMethods.WmTouch || lParam == System.IntPtr.Zero || wParam == System.IntPtr.Zero)
        {
            Prune();
            return false;
        }

        var count = (int)(wParam.ToInt64() & 0xFFFF);
        if (count <= 0 || count > 16)
        {
            return false;
        }

        var inputs = new NativeMethods.TouchInput[count];
        if (!NativeMethods.GetTouchInputInfo(lParam, count, inputs, Marshal.SizeOf(typeof(NativeMethods.TouchInput))))
        {
            return false;
        }

        var now = NmCompat.TickCount64;
        for (var i = 0; i < count; i++)
        {
            var input = inputs[i];
            var x = input.X / 100.0;
            var y = input.Y / 100.0;
            // 抬起消息里的坐标也记下来：触摸拖动收尾时用最后一刻的真实位置定位。
            _lastX = x;
            _lastY = y;
            _lastStamp = now;
            _hasLast = true;
            if ((input.DwFlags & NativeMethods.TouchEventFlagUp) != 0)
            {
                _points.Remove(input.DwID);
                continue;
            }

            _points[input.DwID] = new Entry(x, y, now);
            _lastId = input.DwID;
        }

        Prune();
        return true;
    }

    /// <summary>最近一次 WM_TOUCH 里出现的触点坐标（含抬起那一帧），用于拖动收尾定位。</summary>
    public bool TryGetLastPoint(out double x, out double y)
    {
        if (_hasLast && NmCompat.TickCount64 - _lastStamp <= 500)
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
            Prune();
            return _lastId;
        }
    }

    /// <summary>取指定触点的屏幕物理坐标；该触点已抬起/过期时回落到最近活动触点。</summary>
    public bool TryGetPoint(int id, out double x, out double y)
    {
        Prune();
        if (id >= 0 && _points.TryGetValue(id, out var entry))
        {
            x = entry.X;
            y = entry.Y;
            return true;
        }

        if (_lastId >= 0 && _points.TryGetValue(_lastId, out var latest))
        {
            x = latest.X;
            y = latest.Y;
            return true;
        }

        x = 0;
        y = 0;
        return false;
    }

    private void Prune()
    {
        var now = NmCompat.TickCount64;
        List<int>? expired = null;
        foreach (var pair in _points)
        {
            if (now - pair.Value.Stamp <= 2000)
            {
                continue;
            }

            (expired ??= new List<int>()).Add(pair.Key);
        }

        if (expired is not null)
        {
            foreach (var id in expired)
            {
                _points.Remove(id);
            }
        }

        if (_lastId >= 0 && !_points.ContainsKey(_lastId))
        {
            _lastId = -1;
            var newest = long.MinValue;
            foreach (var pair in _points)
            {
                if (pair.Value.Stamp >= newest)
                {
                    newest = pair.Value.Stamp;
                    _lastId = pair.Key;
                }
            }
        }
    }
}
