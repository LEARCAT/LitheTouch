using System.IO;
using System.Text;
using System.Windows.Threading;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Recognizers;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Services;

/// <summary>一次语音会话的最终结果。</summary>
public sealed class SpeechCompletedEventArgs : EventArgs
{
    public SpeechCompletedEventArgs(string rawText, string finalText, bool canceled, SpeechError? error)
    {
        RawText = rawText;
        FinalText = finalText;
        Canceled = canceled;
        Error = error;
    }

    /// <summary>识别器原始文本（未整理）。</summary>
    public string RawText { get; }

    /// <summary>经 <see cref="SpeechPostProcessor"/> 整理后的文本；取消/出错时为空。</summary>
    public string FinalText { get; }

    public bool Canceled { get; }

    public SpeechError? Error { get; }
}

/// <summary>
/// 语音输入编排：麦克风采集 → 识别器推流 → 部分/最终结果 → 后处理。
/// 所有对外事件都被 marshal 回 UI Dispatcher；识别与转写在后台线程，不阻塞 UI。
/// </summary>
public sealed class SpeechInputController : IDisposable
{
    private readonly Func<AppSettings> _settingsAccessor;
    private readonly ISpeechRecognizer _recognizer;
    private readonly AudioCaptureService _audio;
    private readonly Dispatcher _dispatcher;
    private readonly SpeechSession _session = new();
    private readonly StringBuilder _finalText = new();

    private bool _starting;
    private int _outcomeRaised;
    private long _lastLevelTicks;
    private bool _disposed;
    private SpeechError? _pendingError;

    public SpeechInputController(
        Func<AppSettings> settingsAccessor,
        ISpeechRecognizer recognizer,
        AudioCaptureService? audioCapture = null,
        Dispatcher? dispatcher = null)
    {
        _settingsAccessor = settingsAccessor ?? throw new ArgumentNullException(nameof(settingsAccessor));
        _recognizer = recognizer ?? throw new ArgumentNullException(nameof(recognizer));
        _audio = audioCapture ?? new AudioCaptureService();
        _dispatcher = dispatcher ?? Dispatcher.CurrentDispatcher;

        _session.StateChanged += (_, state) => Post(() => StateChanged?.Invoke(this, state));
        _audio.DataAvailable += OnAudioChunk;
        _audio.Stopped += OnAudioStopped;
        _audio.Error += OnAudioError;
        _recognizer.PartialResultReceived += OnPartialResult;
        _recognizer.FinalResultReceived += OnFinalResult;
        _recognizer.ErrorOccurred += OnRecognizerError;
    }

    public event EventHandler<SpeechSessionState>? StateChanged;

    public event EventHandler<string>? PartialTextChanged;

    public event EventHandler<SpeechCompletedEventArgs>? Completed;

    /// <summary>归一化音量（0~1），用于界面波形。</summary>
    public event EventHandler<double>? LevelChanged;

    public SpeechSessionState State => _session.State;

    public bool IsActive => _session.IsActive;

    public string RecognizerName => _recognizer.Name;

    public SpeechBackendKind Backend => _recognizer.Kind;

    /// <summary>最近一次错误的用户可读说明。</summary>
    public string? LastError { get; private set; }

    public async Task<SpeechAvailability> CheckAvailabilityAsync()
    {
        var settings = _settingsAccessor();

        // Whisper 的「模型路径为空 / 文件不存在」由 Core 的选择逻辑统一判定，
        // 保证设置页与录音入口使用同一套错误码和引导文案。
        if (settings.SpeechBackend == SpeechBackendKind.Whisper)
        {
            var selection = SpeechBackendSelector.Select(
                settings.SpeechBackend,
                settings.WhisperModelPath,
                new SpeechBackendProbe(SystemSpeechAvailable: true, FileExists: File.Exists));

            if (!selection.CanUse && selection.Error is { } error)
            {
                return SpeechAvailability.Unavailable(error);
            }
        }

        try
        {
            return await _recognizer.CheckAvailabilityAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return SpeechAvailability.Unavailable(new SpeechError(
                SpeechErrorCode.BackendUnavailable,
                $"语音后端检查失败：{ex.Message}"));
        }
    }

    /// <summary>开始录音。不阻塞 UI；失败通过 <see cref="Completed"/> 返回错误。</summary>
    public async Task StartAsync()
    {
        if (_disposed || _starting || _session.IsActive)
        {
            return;
        }

        _starting = true;
        LastError = null;
        Volatile.Write(ref _pendingError, null);
        _finalText.Clear();
        Interlocked.Exchange(ref _outcomeRaised, 0);

        try
        {
            var availability = await CheckAvailabilityAsync().ConfigureAwait(true);
            if (!availability.IsAvailable)
            {
                Fail(availability.Error ?? new SpeechError(SpeechErrorCode.BackendUnavailable, availability.Message));
                return;
            }

            _audio.MaxDurationSeconds = NmCompat.Clamp(
                _settingsAccessor().SpeechMaxDurationSeconds,
                SpeechBackendSelector.MinDurationSeconds,
                SpeechBackendSelector.MaxDurationSeconds);

            await _recognizer.StartAsync().ConfigureAwait(true);

            if (!_audio.Start())
            {
                // 具体错误已由 AudioCaptureService.Error 抛出；这里只负责收尾。
                Fail(new SpeechError(
                    SpeechErrorCode.AudioDeviceError,
                    SpeechBackendCatalog.GuidanceOf(SpeechErrorCode.AudioDeviceError)!));
                return;
            }

            if (!_session.TryStart())
            {
                _audio.Stop();
                await _recognizer.StopAsync().ConfigureAwait(false);
            }
        }
        catch (SpeechBackendException ex)
        {
            Fail(ex.Error);
        }
        catch (Exception ex)
        {
            Fail(new SpeechError(
                SpeechErrorCode.RecognitionFailed,
                $"{SpeechBackendCatalog.GuidanceOf(SpeechErrorCode.RecognitionFailed)}（{ex.Message}）"));
        }
        finally
        {
            _starting = false;
        }
    }

    /// <summary>用户主动停止并等待最终结果。</summary>
    public Task StopAsync() => FinalizeAsync();

    /// <summary>取消录音：不产生任何文本（Esc / 隐藏面板）。</summary>
    public async Task CancelAsync()
    {
        if (!_session.TryCancel())
        {
            return;
        }

        _finalText.Clear();
        _audio.Stop();

        try
        {
            await _recognizer.StopAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 取消路径不抛出。
        }

        RaiseOutcome(new SpeechCompletedEventArgs(string.Empty, string.Empty, canceled: true, error: null));
    }

    private async Task FinalizeAsync()
    {
        if (!_session.TryBeginFinalize())
        {
            return;
        }

        _audio.Stop();

        try
        {
            await _recognizer.StopAsync().ConfigureAwait(false);
        }
        catch (SpeechBackendException ex)
        {
            Fail(ex.Error);
            return;
        }
        catch (Exception ex)
        {
            Fail(new SpeechError(
                SpeechErrorCode.RecognitionFailed,
                $"{SpeechBackendCatalog.GuidanceOf(SpeechErrorCode.RecognitionFailed)}（{ex.Message}）"));
            return;
        }

        // 期间可能被 Esc 取消或已经失败。
        if (_session.State != SpeechSessionState.Finalizing)
        {
            return;
        }

        // 识别器可能通过 Error 事件报告了具体原因（例如录音过短、模型损坏）。
        // 这个错误在 UI 线程的 Fail 执行前就要优先于「没有识别结果」。
        if (Volatile.Read(ref _pendingError) is { } pendingError)
        {
            Fail(pendingError);
            return;
        }

        var raw = _finalText.ToString();
        var final = SpeechPostProcessor.Process(raw, isFinal: true);

        _session.TryComplete();
        RaiseOutcome(new SpeechCompletedEventArgs(raw, final, canceled: false, error: null));
    }

    private void OnAudioChunk(object? sender, AudioChunkEventArgs e)
    {
        if (!_session.IsRecording)
        {
            return;
        }

        _recognizer.PushAudio(e.Pcm16);

        var now = NmCompat.TickCount64;
        if (now - _lastLevelTicks >= 50)
        {
            _lastLevelTicks = now;
            var level = e.Rms;
            Post(() => LevelChanged?.Invoke(this, level));
        }
    }

    private void OnAudioStopped(object? sender, AudioCaptureStopReason reason)
    {
        switch (reason)
        {
            case AudioCaptureStopReason.Silence:
            case AudioCaptureStopReason.MaxDuration:
                _ = FinalizeAsync();
                break;
            case AudioCaptureStopReason.Error:
                Post(() =>
                {
                    if (_session.IsActive)
                    {
                        Fail(new SpeechError(
                            SpeechErrorCode.AudioDeviceError,
                            SpeechBackendCatalog.GuidanceOf(SpeechErrorCode.AudioDeviceError)!));
                    }
                });
                break;
        }
    }

    private void OnAudioError(object? sender, SpeechError error)
    {
        Post(() =>
        {
            if (_session.IsRecording || _session.IsFinalizing)
            {
                Fail(error);
            }
        });
    }

    private void OnPartialResult(object? sender, SpeechPartialResultEventArgs e)
    {
        if (!_session.IsRecording)
        {
            return;
        }

        var text = SpeechPostProcessor.Process(e.Text, isFinal: false);
        Post(() => PartialTextChanged?.Invoke(this, text));
    }

    private void OnFinalResult(object? sender, SpeechFinalResultEventArgs e)
    {
        if (_session.State is not (SpeechSessionState.Recording or SpeechSessionState.Finalizing))
        {
            return;
        }

        lock (_finalText)
        {
            _finalText.Append(e.Text);
        }
    }

    private void OnRecognizerError(object? sender, SpeechErrorEventArgs e)
    {
        Volatile.Write(ref _pendingError, e.Error);

        Post(() =>
        {
            if (_session.IsRecording || _session.IsFinalizing)
            {
                Fail(e.Error);
            }
        });
    }

    private void Fail(SpeechError error)
    {
        LastError = error.Message;

        if (_session.IsActive)
        {
            _session.TryFail();
        }
        else
        {
            _session.TryReset();
        }

        _audio.Stop();
        _ = StopRecognizerSafelyAsync();

        RaiseOutcome(new SpeechCompletedEventArgs(string.Empty, string.Empty, canceled: false, error: error));
    }

    private async Task StopRecognizerSafelyAsync()
    {
        try
        {
            await _recognizer.StopAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 已经失败，忽略二次异常。
        }
    }

    private void RaiseOutcome(SpeechCompletedEventArgs args)
    {
        if (Interlocked.Exchange(ref _outcomeRaised, 1) == 1)
        {
            return;
        }

        Post(() => Completed?.Invoke(this, args));
    }

    private void Post(Action action)
    {
        if (_disposed && _dispatcher.HasShutdownStarted)
        {
            return;
        }

        try
        {
            if (_dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                _dispatcher.BeginInvoke(action);
            }
        }
        catch (Exception)
        {
            // 应用退出过程中 Dispatcher 可能已关闭。
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _session.TryCancel();

        _audio.DataAvailable -= OnAudioChunk;
        _audio.Stopped -= OnAudioStopped;
        _audio.Error -= OnAudioError;
        _recognizer.PartialResultReceived -= OnPartialResult;
        _recognizer.FinalResultReceived -= OnFinalResult;
        _recognizer.ErrorOccurred -= OnRecognizerError;

        _audio.Dispose();
        _ = _recognizer.DisposeAsync();
    }
}
