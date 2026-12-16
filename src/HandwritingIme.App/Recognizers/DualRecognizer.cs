using HandwritingIme.Core.Models;
using HandwritingIme.Core.Recognizers;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Recognizers;

/// <summary>
/// 双引擎识别器：优先 Windows Ink，失败 / 无候选时回退 PaddleOCR。
///
/// 策略（对应资料里的推荐）：
/// - Windows 上优先用系统自带 Windows Ink（不用打包模型、速度快）；
/// - 精简收银镜像没装中文手写包、或 Ink 没返回结果时，自动回退 PaddleOCR；
/// - 两个引擎都有结果时按可信度合并候选（Ink 在前、OCR 在后），去重加分。
///
/// Deepin 等非 Windows 平台只有 PaddleOCR（本工程是 Windows WPF，仅保留说明）。
/// </summary>
public sealed class DualRecognizer : IRecognizer
{
    private readonly IRecognizer _primary;
    private readonly IRecognizer _secondary;

    public DualRecognizer(IRecognizer primary, IRecognizer secondary)
    {
        _primary = primary ?? throw new ArgumentNullException(nameof(primary));
        _secondary = secondary ?? throw new ArgumentNullException(nameof(secondary));
    }

    public string Name => $"{_primary.Name} + {_secondary.Name}（双引擎）";

    public async Task<RecognizerAvailability> CheckAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        // 与 RecognizeAsync 同理：Windows Ink 的可用性探测会调用 WinRT 的 GetRecognizers /
        // SetDefaultRecognizer，必须留在 UI STA 线程，不能用 ConfigureAwait(false)。
        var primary = await _primary.CheckAvailabilityAsync(cancellationToken);
        var secondary = await _secondary.CheckAvailabilityAsync(cancellationToken).ConfigureAwait(false);

        if (primary.IsAvailable && secondary.IsAvailable)
        {
            return RecognizerAvailability.Available($"双引擎就绪：{primary.Message}；{secondary.Message}");
        }

        if (primary.IsAvailable)
        {
            return RecognizerAvailability.Available($"主引擎就绪：{primary.Message}（PaddleOCR 未就绪：{secondary.Message}）");
        }

        if (secondary.IsAvailable)
        {
            return RecognizerAvailability.Available($"仅备用引擎就绪：{secondary.Message}（Windows Ink：{primary.Message}）");
        }

        return RecognizerAvailability.Unavailable($"两个识别引擎都不可用：{primary.Message}；{secondary.Message}");
    }

    public async Task<RecognitionResult> RecognizeAsync(
        RecognitionRequest request,
        CancellationToken cancellationToken = default)
    {
        NmCompat.ThrowIfNull(request);
        if (request.IsEmpty)
        {
            return RecognitionResult.Empty("手写板是空的");
        }

        // 1) 主引擎：Windows Ink。优先返回系统识别结果，只有失败 / 无候选时才回退备用引擎。
        //    早期版本每次都并行跑 PaddleOCR 再合并候选，既拖慢速度，又会让通用 OCR 的误识别
        //    挤掉正确的 Ink 候选，这正是用户反馈「识别效率/质量下降」的根因。
        //
        //    关键：这里绝不能用 ConfigureAwait(false)。WindowsInkRecognizer 内部的
        //    InkRecognizerContainer / InkStrokeBuilder 是 CsWinRT 投影的 COM 对象，绑定在
        //    创建它们的 UI STA 线程上；一旦 continuation 被切到线程池线程，跨线程调用这些
        //    对象会触发 native 层 ExecutionEngineException（退出码 0x80131506），.NET 的
        //    try/catch 与全局异常处理器都拦不住，表现就是“手写/识别时闪退”、error.log 无记录。
        //    识别由 UI 线程的自动识别定时器/按钮发起，await 时自然捕获 UI 的同步上下文，
        //    全程留在 UI 线程即可避开该崩溃。
        var primary = await _primary.RecognizeAsync(request, cancellationToken);
        if (primary.HasCandidates)
        {
            return primary;
        }

        // 2) 主引擎无结果 → 回退 PaddleOCR。
        RecognitionResult secondary;
        try
        {
            // PaddleOCR 是纯 HttpClient 调用，无 STA 约束，保留 ConfigureAwait(false)。
            secondary = await _secondary.RecognizeAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            secondary = RecognitionResult.Empty($"备用引擎异常：{ex.Message}");
        }

        if (!secondary.HasCandidates)
        {
            return RecognitionResult.Empty(
                $"两个引擎都没有返回结果。Windows Ink：{primary.Message ?? "无"}；PaddleOCR：{secondary.Message ?? "无"}");
        }

        return secondary;
    }
}
