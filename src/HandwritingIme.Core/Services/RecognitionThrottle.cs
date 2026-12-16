namespace HandwritingIme.Core.Services;

/// <summary>
/// 手写识别的防抖与取消协调：
/// - 抬笔后 <see cref="DebounceMs"/> 毫秒内不再触发，连续书写时只识别最后一段；
/// - 同一时刻只跑一次识别，新触发作废旧任务（Generation 变化后旧结果直接丢弃）；
/// - 忙碌期间不重复启动，避免排队放大延迟。
/// 纯逻辑，可在 Linux 上单测；实际调度（Stopwatch / CancellationToken）由 UI 层负责。
/// </summary>
public sealed class RecognitionThrottle
{
    public const int DefaultDebounceMs = 80;
    public const int MinimumDebounceMs = 0;
    public const int MaximumDebounceMs = 2000;

    private int _debounceMs;
    private long _generation;
    private bool _busy;

    public RecognitionThrottle(int debounceMs = DefaultDebounceMs)
    {
        DebounceMs = debounceMs;
    }

    /// <summary>防抖窗口（毫秒）。</summary>
    public int DebounceMs
    {
        get => _debounceMs;
        set => _debounceMs = NmCompat.Clamp(value, MinimumDebounceMs, MaximumDebounceMs);
    }

    public bool IsBusy => _busy;

    /// <summary>当前代号；取消或重新开始都会 +1。</summary>
    public long Generation => _generation;

    /// <summary>是否应该真正开始识别：不忙、且距最后一次输入已超过防抖窗口。</summary>
    public bool ShouldTrigger(long lastInputTimestampMs, long nowTimestampMs)
    {
        if (_busy)
        {
            return false;
        }

        return nowTimestampMs - lastInputTimestampMs >= _debounceMs;
    }

    /// <summary>开始一次识别，返回本次代号；此前未完成的识别结果作废。</summary>
    public long Begin()
    {
        _generation++;
        _busy = true;
        return _generation;
    }

    /// <summary>作废当前识别（例如继续书写、清空、隐藏面板）。</summary>
    public void Cancel()
    {
        _generation++;
        _busy = false;
    }

    /// <summary>本次识别是否仍是最新（旧结果应丢弃）。</summary>
    public bool IsCurrent(long ticket) => ticket == _generation && _busy;

    /// <summary>识别结束；只有仍是最新代号时才清除忙碌标记，避免旧任务清掉新任务的状态。</summary>
    public void Complete(long ticket)
    {
        if (ticket == _generation)
        {
            _busy = false;
        }
    }

    public void Reset()
    {
        _generation++;
        _busy = false;
    }
}
