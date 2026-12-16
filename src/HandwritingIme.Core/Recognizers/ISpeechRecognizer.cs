using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Recognizers;

/// <summary>部分识别结果（边说边出字）。</summary>
public sealed class SpeechPartialResultEventArgs : EventArgs
{
    public SpeechPartialResultEventArgs(string text, double confidence = 0d)
    {
        Text = text ?? string.Empty;
        Confidence = confidence;
    }

    public string Text { get; }

    public double Confidence { get; }
}

/// <summary>最终识别结果。</summary>
public sealed class SpeechFinalResultEventArgs : EventArgs
{
    public SpeechFinalResultEventArgs(string text, double confidence = 0d)
    {
        Text = text ?? string.Empty;
        Confidence = confidence;
    }

    public string Text { get; }

    public double Confidence { get; }
}

/// <summary>识别过程中的错误（带明确错误码）。</summary>
public sealed class SpeechErrorEventArgs : EventArgs
{
    public SpeechErrorEventArgs(SpeechError error)
    {
        Error = error ?? throw new ArgumentNullException(nameof(error));
    }

    public SpeechError Error { get; }
}

/// <summary>
/// 可插拔语音识别后端：开始 / 推流 / 停止 + 部分结果 / 最终结果 / 错误事件。
/// 实现方不保证事件在 UI 线程触发，调用方需要自行 marshal。
/// </summary>
public interface ISpeechRecognizer : IAsyncDisposable
{
    /// <summary>展示用名称。</summary>
    string Name { get; }

    SpeechBackendKind Kind { get; }

    /// <summary>
    /// 探测后端是否可用（中文识别器是否存在、模型文件是否就绪）。
    /// 实现方不得抛出未包装异常。
    /// </summary>
    Task<SpeechAvailability> CheckAvailabilityAsync(CancellationToken cancellationToken = default);

    /// <summary>开始一次识别会话。失败时抛出 <see cref="SpeechBackendException"/>。</summary>
    Task StartAsync(CancellationToken cancellationToken = default);

    /// <summary>推入 16 kHz / 单声道 / 16 bit 小端 PCM 数据。可在任意线程调用。</summary>
    void PushAudio(ReadOnlySpan<byte> pcm16);

    /// <summary>停止推流并等待最终结果（Whisper 会在此阶段做一次完整转写）。</summary>
    Task StopAsync(CancellationToken cancellationToken = default);

    event EventHandler<SpeechPartialResultEventArgs>? PartialResultReceived;

    event EventHandler<SpeechFinalResultEventArgs>? FinalResultReceived;

    event EventHandler<SpeechErrorEventArgs>? ErrorOccurred;
}

/// <summary>带错误码的语音后端异常，便于 UI 给出安装/配置引导。</summary>
public sealed class SpeechBackendException : Exception
{
    public SpeechBackendException(SpeechError error, Exception? innerException = null)
        : base(error.Message, innerException)
    {
        Error = error;
    }

    public SpeechError Error { get; }
}
