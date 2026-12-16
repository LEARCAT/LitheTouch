using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class SpeechSessionTests
{
    [Fact]
    public void NewSession_IsIdle()
    {
        var session = new SpeechSession();

        Assert.Equal(SpeechSessionState.Idle, session.State);
        Assert.False(session.IsActive);
        Assert.Null(session.PreviousState);
    }

    [Fact]
    public void Start_ThenFinalize_ThenComplete()
    {
        var session = new SpeechSession();

        Assert.True(session.TryStart());
        Assert.Equal(SpeechSessionState.Recording, session.State);
        Assert.True(session.IsActive);

        Assert.True(session.TryBeginFinalize());
        Assert.Equal(SpeechSessionState.Finalizing, session.State);
        Assert.True(session.IsFinalizing);

        Assert.True(session.TryComplete());
        Assert.Equal(SpeechSessionState.Idle, session.State);
        Assert.False(session.IsActive);
    }

    [Fact]
    public void InvalidTransitions_AreRejectedAndStateUnchanged()
    {
        var session = new SpeechSession();

        Assert.False(session.TryBeginFinalize());
        Assert.False(session.TryComplete());
        Assert.False(session.TryCancel());
        Assert.False(session.TryFail());
        Assert.Equal(SpeechSessionState.Idle, session.State);

        Assert.True(session.TryStart());

        // 已经在录音，不能再次开始 / 不能直接算完成。
        Assert.False(session.TryStart());
        Assert.False(session.TryComplete());
        Assert.Equal(SpeechSessionState.Recording, session.State);
    }

    [Fact]
    public void Cancel_FromRecording_EntersCanceled()
    {
        var session = new SpeechSession();
        session.TryStart();

        Assert.True(session.TryCancel());
        Assert.Equal(SpeechSessionState.Canceled, session.State);
        Assert.False(session.IsActive);
        Assert.Equal(SpeechSessionState.Recording, session.PreviousState);
    }

    [Fact]
    public void Cancel_FromFinalizing_EntersCanceled()
    {
        var session = new SpeechSession();
        session.TryStart();
        session.TryBeginFinalize();

        Assert.True(session.TryCancel());
        Assert.Equal(SpeechSessionState.Canceled, session.State);
    }

    [Fact]
    public void Fail_FromRecording_EntersError()
    {
        var session = new SpeechSession();
        session.TryStart();

        Assert.True(session.TryFail());
        Assert.Equal(SpeechSessionState.Error, session.State);
        Assert.False(session.IsActive);
    }

    [Fact]
    public void Start_IsAllowedAgainAfterCanceledOrError()
    {
        var session = new SpeechSession();
        session.TryStart();
        session.TryCancel();

        Assert.True(session.TryStart());
        Assert.Equal(SpeechSessionState.Recording, session.State);

        session.TryFail();
        Assert.True(session.TryStart());
        Assert.Equal(SpeechSessionState.Recording, session.State);
    }

    [Fact]
    public void Reset_ReturnsTerminalStatesToIdle()
    {
        var session = new SpeechSession();
        session.TryStart();
        session.TryCancel();

        Assert.True(session.TryReset());
        Assert.Equal(SpeechSessionState.Idle, session.State);

        session.TryStart();
        session.TryFail();
        Assert.True(session.TryReset());
        Assert.Equal(SpeechSessionState.Idle, session.State);
    }

    [Fact]
    public void Reset_IsRejectedWhileActive()
    {
        var session = new SpeechSession();
        session.TryStart();

        Assert.False(session.TryReset());
        Assert.Equal(SpeechSessionState.Recording, session.State);
    }

    [Fact]
    public void StateChanged_ReportsEveryTransition()
    {
        var session = new SpeechSession();
        var states = new List<SpeechSessionState>();
        session.StateChanged += (_, state) => states.Add(state);

        session.TryStart();
        session.TryBeginFinalize();
        session.TryComplete();
        session.TryCancel(); // 非法，不应触发

        Assert.Equal(
            new[]
            {
                SpeechSessionState.Recording,
                SpeechSessionState.Finalizing,
                SpeechSessionState.Idle,
            },
            states);
    }
}
