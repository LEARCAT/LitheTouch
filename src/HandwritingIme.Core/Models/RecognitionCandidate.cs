namespace HandwritingIme.Core.Models;

/// <summary>
/// 一个识别候选。Score 为 0..1 的置信度（不同识别后端尺度可能不同，仅用于排序/展示）。
/// Rank 由 <c>CandidateRanker</c> 排序后写入（从 1 开始），供 UI 显示数字键提示。
/// </summary>
public sealed record RecognitionCandidate(string Text, double Score = 0d, string Source = "unknown")
{
    public int Rank { get; init; }

    public bool HasText => !string.IsNullOrWhiteSpace(Text);
}
