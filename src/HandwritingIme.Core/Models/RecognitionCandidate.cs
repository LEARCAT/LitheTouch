namespace HandwritingIme.Core.Models;

/// <summary>
/// 一个识别候选。Score 为 0..1 的置信度（不同识别后端尺度可能不同，仅用于排序/展示）。
/// Rank 由 <c>CandidateRanker</c> 排序后写入（从 1 开始），供 UI 显示数字键提示。
/// </summary>
public sealed record RecognitionCandidate(string Text, double Score = 0d, string Source = "unknown")
{
    public int Rank { get; init; }

    /// <summary>候选条显示文本。未设置时回退到 Text；联想候选用它显示完整词组，Text 只存待上屏的后续部分。</summary>
    public string? DisplayText { get; init; }

    public string EffectiveText => string.IsNullOrEmpty(DisplayText) ? Text : DisplayText;

    public bool HasText => !string.IsNullOrWhiteSpace(Text);
}
