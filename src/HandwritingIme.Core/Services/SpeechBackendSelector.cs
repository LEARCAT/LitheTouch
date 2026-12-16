using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 后端探测输入。全部由调用方注入，Core 不直接依赖 Windows / 文件系统（便于单测）。
/// </summary>
public sealed record SpeechBackendProbe(
    bool SystemSpeechAvailable,
    string? SystemSpeechMessage = null,
    bool WhisperRuntimeAvailable = true,
    Func<string, bool>? FileExists = null)
{
    public bool Exists(string path) => (FileExists ?? System.IO.File.Exists)(path);
}

/// <summary>
/// 语音后端选择逻辑：根据设置与探测结果给出「能否使用 + 明确错误码/引导」。
/// 不做静默降级 —— 用户选了什么后端就用什么，不可用时必须说明原因。
/// </summary>
public static class SpeechBackendSelector
{
    public const int MinDurationSeconds = 10;
    public const int MaxDurationSeconds = 300;
    public const int DefaultDurationSeconds = 60;

    public const string ChineseRecognizerGuidance =
        "未找到中文语音识别器。请打开 设置 → 时间和语言 → 语音 → 添加语音 → 中文(简体)，安装中文语音包后重启程序。";

    public const string ModelPathGuidance =
        "尚未配置 Whisper 模型路径。请运行 tools/fetch-whisper-model.ps1 下载模型（推荐 ggml-small.bin），再在设置中填写路径。";

    public const string ModelMissingGuidance =
        "Whisper 模型文件不存在。请运行 tools/fetch-whisper-model.ps1 下载，或重新选择模型路径。";

    public const string RuntimeMissingGuidance =
        "Whisper 原生运行库不可用。请确认发布包包含 Whisper.net.Runtime（win-x64），或改用 Windows 语音识别后端。";

    public static SpeechBackendSelection Select(
        SpeechBackendKind backend,
        string? whisperModelPath,
        SpeechBackendProbe probe)
    {
        NmCompat.ThrowIfNull(probe);

        var displayName = SpeechBackendCatalog.DisplayNameOf(backend);

        switch (backend)
        {
            case SpeechBackendKind.SystemSpeech:
                if (!probe.SystemSpeechAvailable)
                {
                    return SpeechBackendSelection.Unusable(
                        backend,
                        displayName,
                        new SpeechError(
                            SpeechErrorCode.NoChineseRecognizer,
                            string.IsNullOrWhiteSpace(probe.SystemSpeechMessage)
                                ? ChineseRecognizerGuidance
                                : probe.SystemSpeechMessage!));
                }

                return SpeechBackendSelection.Usable(backend, displayName);

            case SpeechBackendKind.Whisper:
                if (string.IsNullOrWhiteSpace(whisperModelPath))
                {
                    return SpeechBackendSelection.Unusable(
                        backend,
                        displayName,
                        new SpeechError(SpeechErrorCode.NotConfigured, ModelPathGuidance));
                }

                if (!probe.Exists(whisperModelPath))
                {
                    return SpeechBackendSelection.Unusable(
                        backend,
                        displayName,
                        new SpeechError(SpeechErrorCode.ModelMissing, ModelMissingGuidance));
                }

                if (!probe.WhisperRuntimeAvailable)
                {
                    return SpeechBackendSelection.Unusable(
                        backend,
                        displayName,
                        new SpeechError(SpeechErrorCode.BackendUnavailable, RuntimeMissingGuidance));
                }

                return SpeechBackendSelection.Usable(backend, displayName);

            default:
                return SpeechBackendSelection.Unusable(
                    backend,
                    displayName,
                    new SpeechError(
                        SpeechErrorCode.NotConfigured,
                        $"未知语音后端（{(int)backend}），请在设置中重新选择。"));
        }
    }
}
