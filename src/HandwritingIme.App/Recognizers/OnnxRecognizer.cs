using HandwritingIme.Core.Recognizers;

namespace HandwritingIme.App.Recognizers;

/// <summary>
/// ONNX 单字识别后端占位实现。
///
/// 接入点（将来替换 Windows Ink 时只需实现这个类，UI 与注入逻辑无需改动）：
/// 1. 模型：单字（或整行）手写识别 ONNX 模型，建议输入为 64x64 灰度图或
///    归一化笔迹序列（[x, y, penState] * N）。
/// 2. 预处理：直接复用 Core 的 <c>StrokeProcessor.Resample</c> / <c>Simplify</c>
///    把 Core.Models.InkStroke 转成固定长度点序列；坐标需按包围盒归一化到 [0,1]。
/// 3. 推理：使用 Microsoft.ML.OnnxRuntime（MIT）加载 .onnx，输出 char 概率分布。
/// 4. 词表：char.txt（每行一个字符），把 argmax 映射成文本；
///    多个候选用 <c>CandidateRanker.Rank</c> 统一排序。
/// 5. 连续模式：先用 <c>StrokeProcessor.SegmentIntoCharacters</c> 切字，再逐字推理拼接。
///
/// 目前未接入模型，统一返回"不可用"，调用方会提示用户改用 Windows Ink。
/// </summary>
public sealed class OnnxRecognizer : IRecognizer
{
    public const string NotImplementedMessage =
        "ONNX 识别后端尚未接入模型（占位实现）。请在 Recognizers/OnnxRecognizer.cs 中按注释接入 .onnx 模型，或改用 Windows Ink 后端。";

    public string Name => "ONNX 单字模型（占位）";

    public Task<RecognizerAvailability> CheckAvailabilityAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(RecognizerAvailability.Unavailable(NotImplementedMessage));

    public Task<RecognitionResult> RecognizeAsync(RecognitionRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult(RecognitionResult.Empty(NotImplementedMessage));
}
