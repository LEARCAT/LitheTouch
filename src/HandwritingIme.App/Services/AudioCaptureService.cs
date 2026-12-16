using System.Diagnostics;
using System.Runtime.InteropServices;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace HandwritingIme.App.Services;

/// <summary>录音结束原因。</summary>
public enum AudioCaptureStopReason
{
    /// <summary>用户主动停止。</summary>
    Stopped = 0,

    /// <summary>检测到持续静音，自动结束。</summary>
    Silence = 1,

    /// <summary>达到最长录音时长。</summary>
    MaxDuration = 2,

    /// <summary>设备/权限错误。</summary>
    Error = 3,
}

public sealed class AudioChunkEventArgs : EventArgs
{
    public AudioChunkEventArgs(byte[] pcm16, double rms)
    {
        Pcm16 = pcm16;
        Rms = rms;
    }

    /// <summary>16 kHz / 单声道 / 16 bit 小端 PCM。</summary>
    public byte[] Pcm16 { get; }

    /// <summary>归一化 RMS（0~1），用于波形显示与静音检测。</summary>
    public double Rms { get; }
}

/// <summary>
/// 麦克风采集：WASAPI → 重采样为 16 kHz / 单声道 / 16 bit，按 20 ms 分块抛出。
/// 支持静音自动结束与最长录音时长；所有音频只在本机内存中流转，不落盘、不上传。
/// </summary>
public sealed class AudioCaptureService : IDisposable
{
    public const int SampleRate = 16000;
    public const int Channels = 1;
    public const int BitsPerSample = 16;
    public const int BytesPerSecond = SampleRate * Channels * (BitsPerSample / 8);

    /// <summary>有效录音的最短长度（0.1 秒），低于此值视为没录到声音。</summary>
    public const int MinimumPcmBytes = BytesPerSecond / 10;

    private const int BlockBytes = 640; // 20 ms

    private readonly object _gate = new();

    private WasapiCapture? _capture;
    private BufferedWaveProvider? _buffer;
    private MediaFoundationResampler? _resampler;
    private CancellationTokenSource? _pumpCts;
    private Task? _pumpTask;
    private Stopwatch? _elapsed;
    private DateTime _lastVoiceUtc;
    private bool _hasVoice;
    private int _stopSignaled;
    private bool _disposed;

    /// <summary>最长录音时长（秒），由设置传入。</summary>
    public int MaxDurationSeconds { get; set; } = SpeechBackendSelector.DefaultDurationSeconds;

    /// <summary>判定为「有声音」的 RMS 阈值。</summary>
    public double SilenceRmsThreshold { get; set; } = 0.012;

    /// <summary>连续静音多久后自动结束。</summary>
    public TimeSpan SilenceTimeout { get; set; } = TimeSpan.FromSeconds(1.6);

    /// <summary>开始录音后至少经过多久才允许静音自动结束（避免开头误判）。</summary>
    public TimeSpan MinimumSilenceWindow { get; set; } = TimeSpan.FromSeconds(0.8);

    public bool IsCapturing { get; private set; }

    /// <summary>采集到 16 kHz 单声道 16 bit PCM（后台线程）。</summary>
    public event EventHandler<AudioChunkEventArgs>? DataAvailable;

    /// <summary>录音结束（后台线程），只触发一次。</summary>
    public event EventHandler<AudioCaptureStopReason>? Stopped;

    /// <summary>采集/设备错误（后台线程）。</summary>
    public event EventHandler<SpeechError>? Error;

    /// <summary>开始录音。失败时通过 <see cref="Error"/> 返回明确错误码并返回 false。</summary>
    public bool Start()
    {
        lock (_gate)
        {
            if (_disposed || IsCapturing)
            {
                return false;
            }

            Interlocked.Exchange(ref _stopSignaled, 0);
            _hasVoice = false;
            _lastVoiceUtc = DateTime.UtcNow;

            try
            {
                var capture = new WasapiCapture();
                capture.DataAvailable += OnCaptureData;
                capture.RecordingStopped += OnCaptureStopped;

                var captureFormat = capture.WaveFormat;
                var direct = captureFormat.SampleRate == SampleRate
                    && captureFormat.Channels == Channels
                    && captureFormat.BitsPerSample == BitsPerSample
                    && captureFormat.Encoding == WaveFormatEncoding.Pcm;

                _capture = capture;

                if (!direct)
                {
                    // WASAPI 共享模式通常给出设备混音格式（如 48 kHz float），这里统一重采样。
                    _buffer = new BufferedWaveProvider(captureFormat)
                    {
                        DiscardOnBufferOverflow = true,
                        BufferDuration = TimeSpan.FromSeconds(2),
                    };
                    _resampler = new MediaFoundationResampler(_buffer, new WaveFormat(SampleRate, BitsPerSample, Channels))
                    {
                        ResamplerQuality = 60,
                    };
                }

                capture.StartRecording();
                _elapsed = Stopwatch.StartNew();
                IsCapturing = true;

                if (_resampler is not null)
                {
                    _pumpCts = new CancellationTokenSource();
                    _pumpTask = Task.Run(() => PumpAsync(_pumpCts.Token));
                }

                return true;
            }
            catch (Exception ex)
            {
                RaiseError(MapException(ex));
                CleanupDevice();
                return false;
            }
        }
    }

    /// <summary>用户主动停止（非阻塞，结束后触发 <see cref="Stopped"/>）。</summary>
    public void Stop() => StopInternal(AudioCaptureStopReason.Stopped);

    private async Task PumpAsync(CancellationToken cancellationToken)
    {
        var block = new byte[BlockBytes];

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var resampler = _resampler;
                if (resampler is null)
                {
                    break;
                }

                var read = resampler.Read(block, 0, block.Length);
                if (read > 0)
                {
                    ProcessPcm(block, read);
                }
                else
                {
                    await Task.Delay(10, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                RaiseError(MapException(ex));
                StopInternal(AudioCaptureStopReason.Error);
                break;
            }
        }
    }

    private void OnCaptureData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0)
        {
            return;
        }

        try
        {
            if (_resampler is not null)
            {
                _buffer?.AddSamples(e.Buffer, 0, e.BytesRecorded);
                return;
            }

            ProcessPcm(e.Buffer, e.BytesRecorded);
        }
        catch (Exception ex)
        {
            RaiseError(MapException(ex));
            StopInternal(AudioCaptureStopReason.Error);
        }
    }

    private void ProcessPcm(byte[] buffer, int count)
    {
        var pcm = new byte[count];
        Array.Copy(buffer, pcm, count);

        var rms = ComputeRms(pcm, count);
        DataAvailable?.Invoke(this, new AudioChunkEventArgs(pcm, rms));

        var now = DateTime.UtcNow;
        if (rms >= SilenceRmsThreshold)
        {
            _lastVoiceUtc = now;
            _hasVoice = true;
        }

        var elapsed = _elapsed?.Elapsed ?? TimeSpan.Zero;
        if (elapsed.TotalSeconds >= Math.Max(1, MaxDurationSeconds))
        {
            StopInternal(AudioCaptureStopReason.MaxDuration);
            return;
        }

        if (_hasVoice
            && elapsed >= MinimumSilenceWindow
            && now - _lastVoiceUtc >= SilenceTimeout)
        {
            StopInternal(AudioCaptureStopReason.Silence);
        }
    }

    private static double ComputeRms(byte[] pcm16, int count)
    {
        var samples = count / 2;
        if (samples == 0)
        {
            return 0;
        }

        double sum = 0;
        for (var index = 0; index < samples; index++)
        {
            var sample = (short)(pcm16[index * 2] | (pcm16[index * 2 + 1] << 8));
            var normalized = sample / 32768d;
            sum += normalized * normalized;
        }

        return Math.Sqrt(sum / samples);
    }

    private void StopInternal(AudioCaptureStopReason reason)
    {
        if (Interlocked.Exchange(ref _stopSignaled, 1) == 1)
        {
            return;
        }

        IsCapturing = false;

        try
        {
            _capture?.StopRecording();
        }
        catch (Exception)
        {
            // 设备已被移除时 StopRecording 可能抛异常，忽略。
        }

        _pumpCts?.Cancel();
        var pump = _pumpTask;

        _ = Task.Run(async () =>
        {
            if (pump is not null)
            {
                try
                {
                    await pump.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 采集线程退出异常由 Error 事件单独报告。
                }
            }

            CleanupDevice();
            Stopped?.Invoke(this, reason);
        });
    }

    private void OnCaptureStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
        {
            RaiseError(MapException(e.Exception));
            StopInternal(AudioCaptureStopReason.Error);
            return;
        }

        // 用户/静音/超时停止时 StopInternal 已置位，这里只处理设备自行停止。
        if (Volatile.Read(ref _stopSignaled) == 0)
        {
            StopInternal(AudioCaptureStopReason.Stopped);
        }
    }

    private void RaiseError(SpeechError error) => Error?.Invoke(this, error);

    private void CleanupDevice()
    {
        _pumpCts?.Dispose();
        _pumpCts = null;
        _pumpTask = null;

        try
        {
            _resampler?.Dispose();
        }
        catch (Exception)
        {
            // 释放失败不影响后续采集。
        }

        _resampler = null;
        _buffer = null;

        var capture = _capture;
        _capture = null;
        if (capture is not null)
        {
            capture.DataAvailable -= OnCaptureData;
            capture.RecordingStopped -= OnCaptureStopped;
            try
            {
                capture.Dispose();
            }
            catch (Exception)
            {
                // 同上。
            }
        }

        _elapsed?.Stop();
        _elapsed = null;
    }

    private static SpeechError MapException(Exception exception)
    {
        var code = exception switch
        {
            UnauthorizedAccessException => SpeechErrorCode.PermissionDenied,
            COMException com when com.HResult == unchecked((int)0x80070005) => SpeechErrorCode.PermissionDenied,
            COMException com when com.HResult == unchecked((int)0x80070490) => SpeechErrorCode.MicrophoneUnavailable,
            _ => SpeechErrorCode.AudioDeviceError,
        };

        var guidance = SpeechBackendCatalog.GuidanceOf(code) ?? "音频采集失败。";
        return new SpeechError(code, $"{guidance}（{exception.Message}）");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (IsCapturing)
        {
            StopInternal(AudioCaptureStopReason.Stopped);
        }

        try
        {
            _pumpTask?.Wait(TimeSpan.FromMilliseconds(500));
        }
        catch (Exception)
        {
            // 退出路径不阻塞。
        }

        CleanupDevice();
    }
}
