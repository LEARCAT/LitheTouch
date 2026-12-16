using System.IO;
using System.Text;
using HandwritingIme.App.Services;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Recognizers;
using HandwritingIme.Core.Services;
using Whisper.net;

namespace HandwritingIme.App.Recognizers;

/// <summary>
/// Whisper.net（whisper.cpp，MIT）本地语音识别。
/// 录音期间把 16 kHz / 单声道 / 16 bit PCM 缓存在内存里，停止后一次性转写；
/// 因此没有「边说边出字」的部分结果（实时文字由 SAPI 后端提供）。
/// 模型文件不入库，路径来自设置；缺失时返回明确的 ModelMissing 引导。
/// </summary>
public sealed class WhisperSpeechRecognizer : ISpeechRecognizer
{
    private readonly string _modelPath;
    private readonly object _gate = new();
    private readonly object _factoryGate = new();

    private MemoryStream _pcm = new();
    private bool _recording;
    private WhisperFactory? _factory;
    private Task<string>? _transcription;
    private bool _disposed;

    public WhisperSpeechRecognizer(string modelPath)
    {
        _modelPath = modelPath?.Trim() ?? string.Empty;
    }

    public string Name => "Whisper 本地模型";

    public SpeechBackendKind Kind => SpeechBackendKind.Whisper;

    // Whisper 是非流式模型：录音结束后一次性转写，因此不会触发部分结果事件。
#pragma warning disable CS0067
    public event EventHandler<SpeechPartialResultEventArgs>? PartialResultReceived;
#pragma warning restore CS0067

    public event EventHandler<SpeechFinalResultEventArgs>? FinalResultReceived;

    public event EventHandler<SpeechErrorEventArgs>? ErrorOccurred;

    public Task<SpeechAvailability> CheckAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_modelPath))
        {
            return Task.FromResult(SpeechAvailability.Unavailable(new SpeechError(
                SpeechErrorCode.NotConfigured,
                SpeechBackendSelector.ModelPathGuidance)));
        }

        if (!File.Exists(_modelPath))
        {
            return Task.FromResult(SpeechAvailability.Unavailable(new SpeechError(
                SpeechErrorCode.ModelMissing,
                SpeechBackendSelector.ModelMissingGuidance)));
        }

        return Task.FromResult(SpeechAvailability.Available(
            $"Whisper 模型已就绪：{Path.GetFileName(_modelPath)}"));
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            ThrowIfDisposed();

            _pcm.Dispose();
            _pcm = new MemoryStream();
            _recording = true;
        }

        return Task.CompletedTask;
    }

    public void PushAudio(ReadOnlySpan<byte> pcm16)
    {
        if (pcm16.IsEmpty)
        {
            return;
        }

        lock (_gate)
        {
            if (!_recording || _disposed)
            {
                return;
            }

            _pcm.Write(pcm16.ToArray(), 0, pcm16.Length);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        byte[] pcm;

        lock (_gate)
        {
            if (!_recording)
            {
                return;
            }

            _recording = false;
            pcm = _pcm.ToArray();
        }

        if (pcm.Length < AudioCaptureService.MinimumPcmBytes)
        {
            ErrorOccurred?.Invoke(this, new SpeechErrorEventArgs(new SpeechError(
                SpeechErrorCode.RecognitionFailed,
                "录音太短或没有采集到音频，请靠近麦克风重试。")));
            return;
        }

        try
        {
            var task = Task.Run(() => TranscribeAsync(pcm, cancellationToken), cancellationToken);
            lock (_gate)
            {
                _transcription = task;
            }

            var text = await task.ConfigureAwait(false);
            FinalResultReceived?.Invoke(this, new SpeechFinalResultEventArgs(text));
        }
        catch (OperationCanceledException)
        {
            // 用户取消，不产生文本。
        }
        catch (SpeechBackendException ex)
        {
            ErrorOccurred?.Invoke(this, new SpeechErrorEventArgs(ex.Error));
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, new SpeechErrorEventArgs(new SpeechError(
                SpeechErrorCode.RecognitionFailed,
                $"{SpeechBackendCatalog.GuidanceOf(SpeechErrorCode.RecognitionFailed)}（{ex.Message}）")));
        }
        finally
        {
            lock (_gate)
            {
                _transcription = null;
            }
        }
    }

    private async Task<string> TranscribeAsync(byte[] pcm, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_modelPath))
        {
            throw new SpeechBackendException(new SpeechError(
                SpeechErrorCode.NotConfigured,
                SpeechBackendSelector.ModelPathGuidance));
        }

        if (!File.Exists(_modelPath))
        {
            throw new SpeechBackendException(new SpeechError(
                SpeechErrorCode.ModelMissing,
                SpeechBackendSelector.ModelMissingGuidance));
        }

        var wav = ToWav(pcm);
        using var stream = new MemoryStream(wav, writable: false);
        using var processor = CreateFactory()
            .CreateBuilder()
            .WithLanguage("zh")
            .WithPrompt("以下是普通话的句子。")
            .WithThreads(Math.Max(1, Environment.ProcessorCount / 2))
            .Build();

        var builder = new StringBuilder();
        await foreach (var segment in processor.ProcessAsync(stream).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            builder.Append(segment.Text);
        }

        return builder.ToString().Trim();
    }

    private WhisperFactory CreateFactory()
    {
        lock (_factoryGate)
        {
            ThrowIfDisposed();
            if (_factory is not null)
            {
                return _factory;
            }

            try
            {
                _factory = WhisperFactory.FromPath(_modelPath);
                return _factory;
            }
            catch (FileNotFoundException ex)
            {
                throw new SpeechBackendException(
                    new SpeechError(SpeechErrorCode.ModelMissing, SpeechBackendSelector.ModelMissingGuidance),
                    ex);
            }
            catch (DllNotFoundException ex)
            {
                throw new SpeechBackendException(
                    new SpeechError(SpeechErrorCode.BackendUnavailable, SpeechBackendSelector.RuntimeMissingGuidance),
                    ex);
            }
            catch (BadImageFormatException ex)
            {
                throw new SpeechBackendException(
                    new SpeechError(SpeechErrorCode.BackendUnavailable, SpeechBackendSelector.RuntimeMissingGuidance),
                    ex);
            }
            catch (Exception ex)
            {
                throw new SpeechBackendException(
                    new SpeechError(
                        SpeechErrorCode.RecognitionFailed,
                        $"{SpeechBackendCatalog.GuidanceOf(SpeechErrorCode.RecognitionFailed)}（{ex.Message}）"),
                    ex);
            }
        }
    }

    private static byte[] ToWav(byte[] pcm)
    {
        var wav = new byte[44 + pcm.Length];
        using var stream = new MemoryStream(wav);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);

        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + pcm.Length);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)AudioCaptureService.Channels);
        writer.Write(AudioCaptureService.SampleRate);
        writer.Write(AudioCaptureService.BytesPerSecond);
        writer.Write((short)(AudioCaptureService.Channels * (AudioCaptureService.BitsPerSample / 8)));
        writer.Write((short)AudioCaptureService.BitsPerSample);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(pcm.Length);
        writer.Write(pcm);
        writer.Flush();

        return wav;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(WhisperSpeechRecognizer));
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        Task<string>? transcription;

        lock (_gate)
        {
            _recording = false;
            transcription = _transcription;
            _pcm.Dispose();
            _pcm = new MemoryStream();
        }

        // 等正在进行的转写结束再释放 Factory，避免原生库在推理中被释放。
        if (transcription is not null)
        {
            try
            {
                await transcription.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 转写失败与取消都不影响释放。
            }
        }

        _disposed = true;

        lock (_factoryGate)
        {
            _factory?.Dispose();
            _factory = null;
        }
    }
}
