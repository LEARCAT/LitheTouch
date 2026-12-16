namespace HandwritingIme.Core.Models;

/// <summary>语音识别后端。</summary>
public enum SpeechBackendKind
{
    /// <summary>Windows 自带的 System.Speech（SAPI）识别器，需要安装中文语音包。</summary>
    SystemSpeech = 0,

    /// <summary>本地 Whisper.net（whisper.cpp）模型，需要单独下载模型文件。</summary>
    Whisper = 1,
}

/// <summary>语音结果的处理方式。</summary>
public enum SpeechResultMode
{
    /// <summary>识别结束后直接通过 TextCommitService 上屏。</summary>
    DirectCommit = 0,

    /// <summary>识别结束后进入候选条 / 评审框，由用户确认或修改。</summary>
    Candidate = 1,
}

/// <summary>语音链路的错误码。界面据此给出可操作的提示，而不是只显示异常文本。</summary>
public enum SpeechErrorCode
{
    None = 0,

    /// <summary>尚未配置后端（例如 Whisper 模型路径为空）。</summary>
    NotConfigured = 1,

    /// <summary>模型文件不存在，需要下载。</summary>
    ModelMissing = 2,

    /// <summary>系统没有安装中文语音识别器。</summary>
    NoChineseRecognizer = 3,

    /// <summary>找不到可用的麦克风。</summary>
    MicrophoneUnavailable = 4,

    /// <summary>系统拒绝了麦克风权限。</summary>
    PermissionDenied = 5,

    /// <summary>音频设备打开/采集失败。</summary>
    AudioDeviceError = 6,

    /// <summary>后端运行时不可用（例如 Whisper 原生库缺失）。</summary>
    BackendUnavailable = 7,

    /// <summary>识别过程失败。</summary>
    RecognitionFailed = 8,

    /// <summary>用户取消（Esc / 隐藏面板），不应产生任何文本。</summary>
    Canceled = 9,

    /// <summary>等待识别结束超时。</summary>
    Timeout = 10,
}

/// <summary>一条语音错误：错误码 + 面向用户的中文说明。</summary>
public sealed record SpeechError(SpeechErrorCode Code, string Message)
{
    public static SpeechError None { get; } = new(SpeechErrorCode.None, string.Empty);

    public bool HasError => Code != SpeechErrorCode.None;

    public override string ToString() => $"{Code}: {Message}";
}

/// <summary>语音后端的可用性探测结果。</summary>
public sealed record SpeechAvailability(bool IsAvailable, string Message, SpeechError? Error = null)
{
    public static SpeechAvailability Available(string message) => new(true, message);

    public static SpeechAvailability Unavailable(SpeechError error) => new(false, error.Message, error);
}

/// <summary>后端选择结果：能否使用，以及不可用时的原因。</summary>
public sealed record SpeechBackendSelection(
    bool CanUse,
    SpeechBackendKind Backend,
    string DisplayName,
    SpeechError? Error)
{
    public static SpeechBackendSelection Usable(SpeechBackendKind backend, string displayName)
        => new(true, backend, displayName, null);

    public static SpeechBackendSelection Unusable(SpeechBackendKind backend, string displayName, SpeechError error)
        => new(false, backend, displayName, error);
}

/// <summary>设置页展示用的后端描述。</summary>
public sealed record SpeechBackendInfo(SpeechBackendKind Kind, string Label, string Description);

/// <summary>后端目录（设置下拉框 + 默认显示名）。</summary>
public static class SpeechBackendCatalog
{
    public static readonly IReadOnlyList<SpeechBackendInfo> All = new[]
    {
        new SpeechBackendInfo(
            SpeechBackendKind.SystemSpeech,
            "Windows 语音识别（SAPI）",
            "系统自带，需要安装中文语音包；实时出字，适合短句"),
        new SpeechBackendInfo(
            SpeechBackendKind.Whisper,
            "Whisper 本地模型",
            "识别更准、支持中英混说；需要下载模型，结束录音后一次性出结果"),
    };

    public static string DisplayNameOf(SpeechBackendKind kind)
        => All.FirstOrDefault(item => item.Kind == kind)?.Label ?? "未知语音后端";

    public static string? GuidanceOf(SpeechErrorCode code) => code switch
    {
        SpeechErrorCode.NotConfigured => "请先在设置里填写 Whisper 模型路径（运行 tools/fetch-whisper-model.ps1 下载）。",
        SpeechErrorCode.ModelMissing => "模型文件不存在：请运行 tools/fetch-whisper-model.ps1 下载，或重新选择模型路径。",
        SpeechErrorCode.NoChineseRecognizer =>
            "未找到中文语音识别器：请打开 设置 → 时间和语言 → 语音 → 添加语音 → 中文(简体)，安装中文语音包后重启程序。",
        SpeechErrorCode.MicrophoneUnavailable => "未找到麦克风：请在 设置 → 系统 → 声音 中确认输入设备已连接并启用。",
        SpeechErrorCode.PermissionDenied =>
            "麦克风权限被拒绝：请打开 设置 → 隐私和安全性 → 麦克风，允许桌面应用访问麦克风。",
        SpeechErrorCode.AudioDeviceError => "音频设备打开失败：请检查麦克风是否被其他程序独占。",
        SpeechErrorCode.BackendUnavailable => "语音后端不可用：请确认 Whisper 原生运行库已随程序发布。",
        SpeechErrorCode.RecognitionFailed => "语音识别失败：请重试，或换用另一语音后端。",
        SpeechErrorCode.Canceled => "已取消语音输入。",
        SpeechErrorCode.Timeout => "等待语音识别结束超时：请缩短录音后重试。",
        _ => null,
    };
}
