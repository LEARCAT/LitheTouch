namespace HandwritingIme.Core.Services;

/// <summary>一次语音会话的状态。</summary>
public enum SpeechSessionState
{
    /// <summary>空闲，可以开始录音。</summary>
    Idle = 0,

    /// <summary>正在录音 / 正向识别器推流。</summary>
    Recording = 1,

    /// <summary>录音已结束，等待识别器给出最终结果。</summary>
    Finalizing = 2,

    /// <summary>用户取消（Esc / 隐藏面板），不得产生任何文本。</summary>
    Canceled = 3,

    /// <summary>出错（设备、权限、后端、模型等）。</summary>
    Error = 4,
}

/// <summary>
/// 语音会话状态机。只允许显式列出的迁移，非法调用返回 false 且不改变状态：
/// Idle → Recording → Finalizing → Idle；
/// Recording / Finalizing → Canceled 或 Error；
/// Canceled / Error → Recording（开始新一次会话）。
/// </summary>
public sealed class SpeechSession
{
    private static readonly SpeechSessionState[] StartableStates =
    {
        SpeechSessionState.Idle,
        SpeechSessionState.Canceled,
        SpeechSessionState.Error,
    };

    public SpeechSessionState State { get; private set; } = SpeechSessionState.Idle;

    /// <summary>上一次迁移前的状态（初始为 null）。</summary>
    public SpeechSessionState? PreviousState { get; private set; }

    public bool IsActive => State is SpeechSessionState.Recording or SpeechSessionState.Finalizing;

    public bool IsRecording => State == SpeechSessionState.Recording;

    public bool IsFinalizing => State == SpeechSessionState.Finalizing;

    public event EventHandler<SpeechSessionState>? StateChanged;

    /// <summary>Idle / Canceled / Error → Recording。</summary>
    public bool TryStart()
    {
        if (Array.IndexOf(StartableStates, State) < 0)
        {
            return false;
        }

        Transition(SpeechSessionState.Recording);
        return true;
    }

    /// <summary>Recording → Finalizing。</summary>
    public bool TryBeginFinalize()
    {
        if (State != SpeechSessionState.Recording)
        {
            return false;
        }

        Transition(SpeechSessionState.Finalizing);
        return true;
    }

    /// <summary>Finalizing → Idle（成功拿到最终结果）。</summary>
    public bool TryComplete()
    {
        if (State != SpeechSessionState.Finalizing)
        {
            return false;
        }

        Transition(SpeechSessionState.Idle);
        return true;
    }

    /// <summary>Recording / Finalizing → Canceled。</summary>
    public bool TryCancel()
    {
        if (!IsActive)
        {
            return false;
        }

        Transition(SpeechSessionState.Canceled);
        return true;
    }

    /// <summary>Recording / Finalizing → Error。</summary>
    public bool TryFail()
    {
        if (!IsActive)
        {
            return false;
        }

        Transition(SpeechSessionState.Error);
        return true;
    }

    /// <summary>Canceled / Error / Idle → Idle，用于界面复位。</summary>
    public bool TryReset()
    {
        if (IsActive)
        {
            return false;
        }

        if (State == SpeechSessionState.Idle)
        {
            return true;
        }

        Transition(SpeechSessionState.Idle);
        return true;
    }

    private void Transition(SpeechSessionState next)
    {
        PreviousState = State;
        State = next;
        StateChanged?.Invoke(this, next);
    }
}
