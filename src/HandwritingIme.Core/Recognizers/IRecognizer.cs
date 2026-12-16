using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Recognizers;

/// <summary>识别器的可用性探测结果。</summary>
public sealed record RecognizerAvailability(bool IsAvailable, string Message)
{
    public static RecognizerAvailability Available(string message) => new(true, message);

    public static RecognizerAvailability Unavailable(string message) => new(false, message);
}

/// <summary>一次识别请求（不可变）。</summary>
public sealed class RecognitionRequest
{
    public RecognitionRequest(IReadOnlyList<InkStroke> strokes, WritingMode mode, int maxCandidates)
    {
        NmCompat.ThrowIfNull(strokes);

        Strokes = strokes;
        Mode = mode;
        MaxCandidates = Math.Max(1, maxCandidates);
    }

    public IReadOnlyList<InkStroke> Strokes { get; }

    public WritingMode Mode { get; }

    public int MaxCandidates { get; }

    public bool IsEmpty => Strokes.Count == 0 || Strokes.All(s => s.IsEmpty);
}

/// <summary>一次识别结果。</summary>
public sealed class RecognitionResult
{
    private static readonly RecognitionCandidate[] NoCandidates = Array.Empty<RecognitionCandidate>();

    private RecognitionResult(IReadOnlyList<RecognitionCandidate> candidates, string? message)
    {
        Candidates = candidates;
        Message = message;
    }

    public IReadOnlyList<RecognitionCandidate> Candidates { get; }

    /// <summary>失败/降级说明；成功时通常为 null。</summary>
    public string? Message { get; }

    public bool HasCandidates => Candidates.Count > 0;

    public static RecognitionResult Empty(string? message = null) => new(NoCandidates, message);

    public static RecognitionResult FromCandidates(IEnumerable<RecognitionCandidate> candidates, string? message = null)
        => new(candidates?.ToArray() ?? NoCandidates, message);
}

/// <summary>
/// 可插拔识别后端。实现方不得抛出未包装的异常给调用方（UI 层仍会兜底）。
/// </summary>
public interface IRecognizer
{
    /// <summary>展示用名称。</summary>
    string Name { get; }

    /// <summary>
    /// 探测后端是否可用。例如 Windows Ink 的 <c>GetRecognizers()</c> 为空，
    /// 说明系统未安装手写识别可选功能，必须向用户给出明确提示。
    /// </summary>
    Task<RecognizerAvailability> CheckAvailabilityAsync(CancellationToken cancellationToken = default);

    Task<RecognitionResult> RecognizeAsync(RecognitionRequest request, CancellationToken cancellationToken = default);
}
