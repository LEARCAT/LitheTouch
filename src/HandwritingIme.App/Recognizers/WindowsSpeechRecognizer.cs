using System.IO;
using System.Runtime.InteropServices;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Recognizers;

namespace HandwritingIme.App.Recognizers;

/// <summary>
/// Windows 自带语音识别（System.Speech / SAPI）。
/// 只接受 16 kHz / 单声道 / 16 bit PCM 推流；内部维护一个阻塞流供 SAPI 读取。
/// 未安装中文语音包时返回 <see cref="SpeechErrorCode.NoChineseRecognizer"/> 与安装引导。
/// 刻意没有使用已废弃的 Microsoft.Speech。
/// </summary>
public sealed class WindowsSpeechRecognizer : ISpeechRecognizer
{
    private readonly object _gate = new();

    private SpeechRecognitionEngine? _engine;
    private PushAudioStream? _stream;
    private TaskCompletionSource<bool>? _completed;

    public string Name => "Windows 语音识别（SAPI）";

    public SpeechBackendKind Kind => SpeechBackendKind.SystemSpeech;

    public event EventHandler<SpeechPartialResultEventArgs>? PartialResultReceived;

    public event EventHandler<SpeechFinalResultEventArgs>? FinalResultReceived;

    public event EventHandler<SpeechErrorEventArgs>? ErrorOccurred;

    public Task<SpeechAvailability> CheckAvailabilityAsync(CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            try
            {
                var info = FindChineseRecognizer();
                return info is null
                    ? SpeechAvailability.Unavailable(new SpeechError(
                        SpeechErrorCode.NoChineseRecognizer,
                        SpeechBackendCatalog.GuidanceOf(SpeechErrorCode.NoChineseRecognizer)!))
                    : SpeechAvailability.Available($"已就绪：{info.Name}");
            }
            catch (Exception ex)
            {
                return SpeechAvailability.Unavailable(new SpeechError(
                    SpeechErrorCode.BackendUnavailable,
                    $"无法枚举系统语音识别器：{ex.Message}"));
            }
        }, cancellationToken);

    public Task StartAsync(CancellationToken cancellationToken = default)
        => Task.Run(StartCore, cancellationToken);

    private void StartCore()
    {
        lock (_gate)
        {
            CleanupEngine();

            var info = FindChineseRecognizer();
            if (info is null)
            {
                throw new SpeechBackendException(new SpeechError(
                    SpeechErrorCode.NoChineseRecognizer,
                    SpeechBackendCatalog.GuidanceOf(SpeechErrorCode.NoChineseRecognizer)!));
            }

            try
            {
                var engine = new SpeechRecognitionEngine(info);
                var stream = new PushAudioStream();
                var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                engine.SetInputToAudioStream(
                    stream,
                    new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
                engine.LoadGrammar(new DictationGrammar());

                engine.SpeechHypothesized += OnSpeechHypothesized;
                engine.SpeechRecognized += OnSpeechRecognized;
                engine.RecognizeCompleted += OnRecognizeCompleted;

                _engine = engine;
                _stream = stream;
                _completed = completed;

                engine.RecognizeAsync(RecognizeMode.Multiple);
            }
            catch (Exception ex)
            {
                CleanupEngine();
                throw new SpeechBackendException(MapException(ex), ex);
            }
        }
    }

    public void PushAudio(ReadOnlySpan<byte> pcm16)
    {
        if (pcm16.IsEmpty)
        {
            return;
        }

        try
        {
            _stream?.Write(pcm16.ToArray());
        }
        catch (Exception)
        {
            // 流已关闭时忽略尾包。
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        SpeechRecognitionEngine? engine;
        TaskCompletionSource<bool>? completed;

        lock (_gate)
        {
            engine = _engine;
            completed = _completed;
            _stream?.Complete();
        }

        if (engine is null)
        {
            return;
        }

        if (completed is not null)
        {
            // 最多等 5 秒让 SAPI 把缓冲里的最后一句识别完。
            var delay = Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            var finished = await Task.WhenAny(completed.Task, delay).ConfigureAwait(false);
            if (finished != completed.Task)
            {
                try
                {
                    engine.RecognizeAsyncCancel();
                }
                catch (Exception)
                {
                    // 引擎可能已自行停止。
                }
            }
        }

        lock (_gate)
        {
            CleanupEngine();
        }
    }

    private void OnSpeechHypothesized(object? sender, SpeechHypothesizedEventArgs e)
    {
        var text = e.Result?.Text;
        if (!string.IsNullOrWhiteSpace(text))
        {
            PartialResultReceived?.Invoke(this, new SpeechPartialResultEventArgs(text, e.Result!.Confidence));
        }
    }

    private void OnSpeechRecognized(object? sender, SpeechRecognizedEventArgs e)
    {
        var text = e.Result?.Text;
        if (!string.IsNullOrWhiteSpace(text))
        {
            FinalResultReceived?.Invoke(this, new SpeechFinalResultEventArgs(text, e.Result!.Confidence));
        }
    }

    private void OnRecognizeCompleted(object? sender, RecognizeCompletedEventArgs e)
    {
        _completed?.TrySetResult(true);

        if (e.Error is not null)
        {
            ErrorOccurred?.Invoke(this, new SpeechErrorEventArgs(MapException(e.Error)));
        }
    }

    private static RecognizerInfo? FindChineseRecognizer()
    {
        var recognizers = SpeechRecognitionEngine.InstalledRecognizers();

        return recognizers.FirstOrDefault(info =>
                   info.Culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
               ?? recognizers.FirstOrDefault(info =>
                   string.Equals(info.Culture.TwoLetterISOLanguageName, "zh", StringComparison.OrdinalIgnoreCase));
    }

    private static SpeechError MapException(Exception exception)
    {
        var code = exception switch
        {
            UnauthorizedAccessException => SpeechErrorCode.PermissionDenied,
            PlatformNotSupportedException => SpeechErrorCode.BackendUnavailable,
            DllNotFoundException => SpeechErrorCode.BackendUnavailable,
            COMException com when com.HResult == unchecked((int)0x80070005) => SpeechErrorCode.PermissionDenied,
            COMException com when com.HResult == unchecked((int)0x80045003) => SpeechErrorCode.NoChineseRecognizer,
            _ => SpeechErrorCode.RecognitionFailed,
        };

        var guidance = SpeechBackendCatalog.GuidanceOf(code) ?? "语音识别失败。";
        return new SpeechError(code, $"{guidance}（{exception.Message}）");
    }

    private void CleanupEngine()
    {
        var engine = _engine;
        _engine = null;

        var stream = _stream;
        _stream = null;

        _completed = null;

        if (engine is not null)
        {
            engine.SpeechHypothesized -= OnSpeechHypothesized;
            engine.SpeechRecognized -= OnSpeechRecognized;
            engine.RecognizeCompleted -= OnRecognizeCompleted;

            try
            {
                engine.RecognizeAsyncCancel();
            }
            catch (Exception)
            {
                // 已停止。
            }

            try
            {
                engine.SetInputToNull();
            }
            catch (Exception)
            {
                // 已释放。
            }

            try
            {
                engine.Dispose();
            }
            catch (Exception)
            {
                // 已释放。
            }
        }

        stream?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 退出路径不抛出。
        }
    }

    /// <summary>供 SAPI 阻塞读取的内存流；支持跨线程写入与结束信号。</summary>
    private sealed class PushAudioStream : Stream
    {
        private readonly Queue<byte[]> _chunks = new();
        private readonly object _gate = new();

        private int _offset;
        private bool _completed;
        private bool _disposed;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count <= 0)
            {
                return 0;
            }

            lock (_gate)
            {
                while (true)
                {
                    if (_disposed)
                    {
                        return 0;
                    }

                    if (_chunks.Count > 0)
                    {
                        var chunk = _chunks.Peek();
                        var available = chunk.Length - _offset;
                        var copy = Math.Min(available, count);
                        Array.Copy(chunk, _offset, buffer, offset, copy);
                        _offset += copy;

                        if (_offset >= chunk.Length)
                        {
                            _chunks.Dequeue();
                            _offset = 0;
                        }

                        return copy;
                    }

                    if (_completed)
                    {
                        return 0;
                    }

                    Monitor.Wait(_gate, 100);
                }
            }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            // net48 的 Stream 没有 Write(ReadOnlySpan<byte>) 虚方法；统一走字节数组。
            if (buffer is null || count <= 0)
            {
                return;
            }

            var chunk = new byte[count];
            Array.Copy(buffer, offset, chunk, 0, count);
            EnqueueChunk(chunk);
        }

        internal void Write(byte[] buffer) => EnqueueChunk(buffer);

        private void EnqueueChunk(byte[] chunk)
        {
            if (chunk.Length == 0)
            {
                return;
            }

            lock (_gate)
            {
                if (_disposed || _completed)
                {
                    return;
                }

                _chunks.Enqueue(chunk);
                Monitor.PulseAll(_gate);
            }
        }

        public void Complete()
        {
            lock (_gate)
            {
                _completed = true;
                Monitor.PulseAll(_gate);
            }
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            lock (_gate)
            {
                _disposed = true;
                _completed = true;
                _chunks.Clear();
                Monitor.PulseAll(_gate);
            }

            base.Dispose(disposing);
        }
    }
}
