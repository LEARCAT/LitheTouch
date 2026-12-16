using HandwritingIme.Core.Models;
using HandwritingIme.Core.Recognizers;

namespace HandwritingIme.App.Recognizers;

/// <summary>按设置创建语音识别后端。</summary>
public static class SpeechRecognizerFactory
{
    public static ISpeechRecognizer Create(SpeechBackendKind backend, string? whisperModelPath)
        => backend switch
        {
            SpeechBackendKind.Whisper => new WhisperSpeechRecognizer(whisperModelPath ?? string.Empty),
            _ => new WindowsSpeechRecognizer(),
        };
}
