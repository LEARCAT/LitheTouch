using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Recognizers;
using HandwritingIme.Core.Services;
using Microsoft.Ink;
using CoreInkStroke = HandwritingIme.Core.Models.InkStroke;
using CoreRecognitionResult = HandwritingIme.Core.Recognizers.RecognitionResult;
using InkRecognizers = Microsoft.Ink.Recognizers;

namespace HandwritingIme.App.Recognizers;

/// <summary>
/// Tablet PC 手写识别后端（Microsoft.Ink / InkObj.dll）。
///
/// Win7 兼容说明：Windows.UI.Input.Inking 属于 WinRT，Win7 上不存在；Tablet PC 识别器
/// 从 Win7 到 Win11 都由系统组件提供（InkObj.dll / mraut.dll），因此作为统一后端。
/// 旧的 InkCollector 控件在 Win11 上确实有异常，但这里只使用无界面的
/// RecognizerContext，不创建 InkCollector，不受该问题影响。
///
/// COM 约束：Recognizer / Ink / RecognizerContext 都是 STA 对象。识别由专用后台 STA
/// 线程执行，避免同步 COM 调用阻塞 UI（这正是旧 WinRT 异步后端的体验），结果以纯数据
/// 回传 UI 线程，不跨线程传递任何 COM 对象。
/// </summary>
public sealed class WindowsInkRecognizer : IRecognizer
{
    /// <summary>识别器为空时的明确提示（含安装路径）。</summary>
    public const string MissingRecognizerMessage =
        "未安装手写识别组件：请打开 设置 → 时间和语言 → 语言和区域 → 中文(简体，中国) → 语言选项 → 手写，" +
        "下载安装后重启本程序。当前无法识别手写内容。";

    private readonly StaRecognizerWorker _worker;

    public WindowsInkRecognizer()
    {
        _worker = new StaRecognizerWorker();
    }

    /// <summary>保留原类型名以免破坏现有工厂/调用方；展示名改为实际后端。</summary>
    public string Name => "Tablet PC 手写识别";

    public async Task<RecognizerAvailability> CheckAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        // 异步等待后台 STA 线程完成 COM 初始化，不再同步阻塞 UI 线程。
        await _worker.InitializationTask.ConfigureAwait(true);

        if (_worker.InitializationError is not null)
        {
            return RecognizerAvailability.Unavailable(
                $"Tablet PC 识别器初始化失败：{_worker.InitializationError}。请确认系统已安装 Tablet PC 组件与中文手写识别器。");
        }

        return RecognizerAvailability.Available($"已就绪：{_worker.RecognizerName}");
    }

    public async Task<CoreRecognitionResult> RecognizeAsync(
        RecognitionRequest request,
        CancellationToken cancellationToken = default)
    {
        NmCompat.ThrowIfNull(request);

        if (request.IsEmpty)
        {
            return CoreRecognitionResult.Empty("手写板是空的");
        }

        var strokes = request.Strokes.Where(s => !s.IsEmpty).ToArray();
        if (strokes.Length == 0)
        {
            return CoreRecognitionResult.Empty("笔迹为空，请重新书写");
        }

        // 异步等待 COM 初始化完成，再判断是否缺识别器；不再依赖构造时的同步等待。
        await _worker.InitializationTask.ConfigureAwait(true);

        if (_worker.InitializationError is not null)
        {
            return CoreRecognitionResult.Empty(MissingRecognizerMessage);
        }

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            // 同步 COM 调用全部在后台 STA 线程完成，UI 线程只 await。
            var texts = await _worker
                .InvokeAsync(recognizer => RecognizeCore(recognizer, strokes, request.MaxCandidates), cancellationToken)
                .ConfigureAwait(true);

            cancellationToken.ThrowIfCancellationRequested();

            if (texts.Length == 0)
            {
                return CoreRecognitionResult.Empty("识别器没有返回结果，请调整笔迹后重试");
            }

            var candidates = ComposeCandidates(
                new[] { (IReadOnlyList<string>)texts },
                request.MaxCandidates,
                request.Mode);

            if (candidates.Count == 0)
            {
                return CoreRecognitionResult.Empty("识别结果为空");
            }

            return CoreRecognitionResult.FromCandidates(candidates);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return CoreRecognitionResult.Empty($"Tablet PC 识别失败：{ex.Message}");
        }
    }

    /// <summary>只在后台 STA 线程内调用，返回纯文本，不把 COM 对象带出线程。</summary>
    private static string[] RecognizeCore(Recognizer? recognizer, CoreInkStroke[] strokes, int maxCandidates)
    {
        if (recognizer is null)
        {
            return Array.Empty<string>();
        }

        using var ink = new Ink();
        foreach (var stroke in strokes)
        {
            AppendStroke(ink, stroke);
        }

        if (ink.Strokes.Count == 0)
        {
            return Array.Empty<string>();
        }

        using var context = recognizer.CreateRecognizerContext();
        context.Strokes = ink.Strokes;

        var recognized = context.Recognize(out _);
        if (recognized is null)
        {
            return Array.Empty<string>();
        }

        var topString = recognized.TopString ?? string.Empty;
        var list = new List<string>();
        AddCandidate(list, topString);

        try
        {
            // 正确的候选 API：按整段识别结果的字符区间取候选。
            // 不要用 ConfidenceAlternates / LineAlternates —— 它们把结果拆成逐字/逐行片段，
            // 会产生「爱/首/守/瘦」这类与整句无关的低质量单字。
            if (topString.Length > 0)
            {
                foreach (var alternate in recognized.GetAlternatesFromSelection(0, topString.Length))
                {
                    AddCandidate(list, (alternate as RecognitionAlternate)?.ToString());
                }
            }
        }
        catch (Exception)
        {
            // 部分识别器不支持区间候选，保留 TopString 兜底。
        }

        // 0xFFFF 是 Tablet PC 识别器「无法匹配」的占位符，不能作为候选上屏。
        return list
            .Where(text => text.IndexOf('\uFFFF') < 0)
            .Distinct(StringComparer.Ordinal)
            .Take(Math.Max(1, maxCandidates))
            .ToArray();
    }

    private static void AddCandidate(List<string> target, string? text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            target.Add(text!);
        }
    }

    private static void AppendStroke(Ink ink, CoreInkStroke stroke)
    {
        var points = new System.Drawing.Point[stroke.Points.Count];
        for (var index = 0; index < stroke.Points.Count; index++)
        {
            var point = stroke.Points[index];
            points[index] = new System.Drawing.Point(
                (int)Math.Round(point.X),
                (int)Math.Round(point.Y));
        }

        if (points.Length == 0)
        {
            return;
        }

        // 单点（轻点）无法构成线段，复制一个点保证至少两个采样点。
        if (points.Length == 1)
        {
            Array.Resize(ref points, 2);
            points[1] = points[0];
        }

        ink.CreateStroke(points);
    }

    private static IReadOnlyList<RecognitionCandidate> ComposeCandidates(
        IReadOnlyList<IReadOnlyList<string>> lineCandidates,
        int maxCandidates,
        WritingMode mode)
    {
        IReadOnlyList<RecognitionCandidate> composed;

        if (lineCandidates.Count == 1)
        {
            // 单行：按识别器给出的顺序作为候选，位置越靠前得分越高。
            var single = lineCandidates[0].Select((text, index) =>
                new RecognitionCandidate(text, 1.0 / (1.0 + index), "tablet-pc"));
            composed = CandidateRanker.Rank(single, maxCandidates);
        }
        else
        {
            // 多行：对每行候选做组合，保证上屏文本包含全部行。
            composed = CandidateComposer.ComposeLines(lineCandidates, maxCandidates);
        }

        if (mode != WritingMode.SingleCharacter)
        {
            return composed;
        }

        // 单字模式：整块手写板只视为一个字，候选只保留首个字符（字素簇）。
        var trimmed = composed.Select((candidate, index) => new RecognitionCandidate(
            FirstTextElement(candidate.Text),
            candidate.Score - (index * 0.0001),
            candidate.Source));

        return CandidateRanker.Rank(trimmed, maxCandidates);
    }

    /// <summary>取首个字素簇（正确处理代理对/组合字符，避免截断 emoji）。</summary>
    private static string FirstTextElement(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var enumerator = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        return enumerator.MoveNext() ? (string)enumerator.Current : text;
    }

    /// <summary>优先选中中文识别器；系统可能同时装有多语言识别器且英文优先。</summary>
    private static Recognizer? SelectRecognizer(InkRecognizers recognizers)
    {
        for (var index = 0; index < recognizers.Count; index++)
        {
            var recognizer = recognizers[index];
            if (recognizer is null)
            {
                continue;
            }

            var name = recognizer.Name ?? string.Empty;
            if (name.Contains("中文", StringComparison.Ordinal) ||
                name.Contains("chinese", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("zh-cn", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("zh-hans", StringComparison.OrdinalIgnoreCase))
            {
                return recognizer;
            }
        }

        return null;
    }

    private static Recognizer? GetDefaultRecognizer(InkRecognizers recognizers)
    {
        try
        {
            return recognizers.GetDefaultRecognizer();
        }
        catch (Exception)
        {
            return recognizers.Count > 0 ? recognizers[0] : null;
        }
    }

    /// <summary>
    /// 长生命周期后台 STA 线程：所有 Tablet PC COM 对象都在这里创建/使用，
    /// 避免同步 Recognize 阻塞 UI，也避免跨线程调用 STA 对象。
    /// </summary>
    private sealed class StaRecognizerWorker
    {
        private readonly BlockingCollection<Action> _queue = new(new ConcurrentQueue<Action>());
        private readonly TaskCompletionSource<bool> _ready =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Thread _thread;
        private Recognizer? _recognizer;

        public StaRecognizerWorker()
        {
            _thread = new Thread(Loop)
            {
                IsBackground = true,
                Name = "LitheTouch.TabletPcRecognizer",
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        /// <summary>后台 STA 线程完成 COM 初始化后完成；调用方据此异步等待，不阻塞 UI 线程。</summary>
        public Task InitializationTask => _ready.Task;

        public string? InitializationError { get; private set; }

        public string RecognizerName { get; private set; } = string.Empty;

        public Task<T> InvokeAsync<T>(Func<Recognizer?, T> operation, CancellationToken cancellationToken)
        {
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (cancellationToken.IsCancellationRequested)
            {
                completion.TrySetCanceled(cancellationToken);
                return completion.Task;
            }

            try
            {
                _queue.Add(() =>
                {
                    // 用户继续书写导致旧代号取消时，直接跳过尚未开始的 COM 识别，
                    // 避免过期的 Recognize 调用占住 STA 线程拖慢新一笔。
                    if (cancellationToken.IsCancellationRequested)
                    {
                        completion.TrySetCanceled(cancellationToken);
                        return;
                    }

                    try
                    {
                        completion.TrySetResult(operation(_recognizer));
                    }
                    catch (OperationCanceledException)
                    {
                        completion.TrySetCanceled();
                    }
                    catch (Exception ex)
                    {
                        completion.TrySetException(ex);
                    }
                });
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }

            return completion.Task;
        }

        private void Loop()
        {
            CoInitializeEx(IntPtr.Zero, 0); // COINIT_APARTMENTTHREADED
            try
            {
                var recognizers = new InkRecognizers();
                if (recognizers.Count == 0)
                {
                    InitializationError = MissingRecognizerMessage;
                }
                else
                {
                    _recognizer = SelectRecognizer(recognizers) ?? GetDefaultRecognizer(recognizers);
                    RecognizerName = _recognizer?.Name ?? string.Empty;
                }
            }
            catch (Exception ex)
            {
                InitializationError = ex.Message;
            }
            finally
            {
                _ready.TrySetResult(true);
            }

            foreach (var work in _queue.GetConsumingEnumerable())
            {
                try
                {
                    work();
                }
                catch (Exception)
                {
                    // 单个工作项的异常已由 TaskCompletionSource 转给调用方。
                }
            }

            CoUninitialize();
        }

        [DllImport("ole32.dll")]
        private static extern int CoInitializeEx(IntPtr reserved, uint coInit);

        [DllImport("ole32.dll")]
        private static extern void CoUninitialize();
    }
}
