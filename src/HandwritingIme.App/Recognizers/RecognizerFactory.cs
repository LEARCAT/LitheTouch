using HandwritingIme.Core.Models;
using HandwritingIme.Core.Recognizers;

namespace HandwritingIme.App.Recognizers;

/// <summary>根据设置创建识别后端。新增后端时只需在这里加分支。</summary>
public static class RecognizerFactory
{
    public static IRecognizer Create(RecognizerKind kind, string? paddleOcrEndpoint = null) => kind switch
    {
        RecognizerKind.Onnx => new OnnxRecognizer(),
        RecognizerKind.PaddleOcr => new PaddleOcrRecognizer(paddleOcrEndpoint),
        RecognizerKind.Dual => new DualRecognizer(
            new WindowsInkRecognizer(),
            new PaddleOcrRecognizer(paddleOcrEndpoint)),
        _ => new WindowsInkRecognizer(),
    };
}
