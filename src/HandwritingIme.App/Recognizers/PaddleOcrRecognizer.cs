using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Recognizers;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Recognizers;

/// <summary>
/// PaddleOCR 手写识别后端（双引擎中的第二引擎）。
///
/// 采用资料里推荐的 rec-only 路线：手写板一笔一划写完后，把整块画布导出成
/// 白底二值图，直接送识别，不做文字框检测（det），省算力、速度更快。
///
/// 推理服务外置：模型与运行时放在 models/paddleocr 目录，由 tools/start-paddleocr.ps1
/// 一键启动一个本地 HTTP 服务（PaddleOCR 官方程序），本类只做客户端。这样
/// exe 保持轻量（36MB 单文件），模型可独立更新 / 换成手写专用模型。
///
/// 服务契约（兼容 tools/paddleocr_server.py）：
///   POST {Endpoint}  body = multipart，字段名 "image"，值 = PNG 字节
///   返回 JSON：{"text": "识别文本", "candidates": ["候选1", ...]}
/// 若服务只返回 text，则 candidates 退化为单个 text。
/// </summary>
public sealed class PaddleOcrRecognizer : IRecognizer
{
    public const string DefaultEndpoint = "http://127.0.0.1:8868/ocr";

    private readonly HttpClient _http;
    private readonly string _endpoint;

    /// <param name="endpoint">本地 PaddleOCR HTTP 服务地址；null / 空用默认值。</param>
    public PaddleOcrRecognizer(string? endpoint = null)
    {
        _endpoint = string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpoint : endpoint.Trim();
        // 回退引擎只在 Ink 无结果时才调用；超时缩短到 5 秒，避免服务卡住时拖慢整个面板。
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
    }

    public string Name => "PaddleOCR";

    public Task<RecognizerAvailability> CheckAvailabilityAsync(CancellationToken cancellationToken = default)
        => ProbeAsync(cancellationToken);

    private async Task<RecognizerAvailability> ProbeAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _endpoint);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.MethodNotAllowed)
            {
                return RecognizerAvailability.Available($"PaddleOCR 服务已就绪：{_endpoint}");
            }

            return RecognizerAvailability.Unavailable(
                $"PaddleOCR 服务返回 {(int)response.StatusCode}，请检查 models/paddleocr 服务是否已启动。");
        }
        catch (Exception ex)
        {
            return RecognizerAvailability.Unavailable(
                $"PaddleOCR 服务未启动（{_endpoint}）：{ex.Message}。请运行 tools/start-paddleocr.ps1 启动本地服务，或改用 Windows Ink。");
        }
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

        try
        {
            // 不再每次识别前先 GET 探测：探测 + POST 两次往返翻倍延迟。
            // 服务未启动时 POST 会立即失败并走到下面的 catch，提示信息保持一致。
            // rec-only 预处理：渲染白底二值图（固定画布、固定线宽）。
            var png = InkToPngRenderer.Render(request.Strokes, width: 320, height: 96, strokeThickness: 3);

            using var content = new MultipartFormDataContent();
            using var image = new ByteArrayContent(png);
            image.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
            content.Add(image, "image", "ink.png");
            content.Add(new StringContent(request.MaxCandidates.ToString(CultureInfo.InvariantCulture)), "maxCandidates");

            using var response = await _http.PostAsync(_endpoint, content, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return RecognitionResult.Empty($"PaddleOCR 识别失败（{(int)response.StatusCode}）：{Truncate(body, 200)}");
            }

            var parsed = ParseResponse(body);
            var candidates = parsed
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Distinct(StringComparer.Ordinal)
                .Select((text, index) => new RecognitionCandidate(
                    NormalizeForMode(text, request.Mode),
                    1.0 / (1.0 + index),
                    "paddle-ocr"))
                .Where(c => c.HasText)
                .ToList();

            if (candidates.Count == 0)
            {
                return RecognitionResult.Empty("PaddleOCR 没有识别出文字，请调整笔迹后重试");
            }

            return RecognitionResult.FromCandidates(CandidateRanker.Rank(candidates, request.MaxCandidates));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            return RecognitionResult.Empty(
                $"PaddleOCR 服务未启动（{_endpoint}）：{ex.Message}。请运行 tools/start-paddleocr.ps1，或改用 Windows Ink。");
        }
        catch (Exception ex)
        {
            return RecognitionResult.Empty($"PaddleOCR 识别失败：{ex.Message}");
        }
    }

    private static IReadOnlyList<string> ParseResponse(string json)
    {
        var results = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("candidates", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    var text = item.ValueKind == JsonValueKind.String
                        ? item.GetString()
                        : item.TryGetProperty("text", out var t) ? t.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        results.Add(text.Trim());
                    }
                }
            }

            if (root.TryGetProperty("text", out var single) && single.ValueKind == JsonValueKind.String)
            {
                var textValue = single.GetString();
                if (!string.IsNullOrWhiteSpace(textValue))
                {
                    results.Add(textValue.Trim());
                }
            }
        }
        catch (JsonException)
        {
            // 非 JSON（例如纯文本服务）：整段作为一行文本。
            if (!string.IsNullOrWhiteSpace(json))
            {
                results.Add(json.Trim());
            }
        }

        return results;
    }

    private static string NormalizeForMode(string text, WritingMode mode)
    {
        if (mode != WritingMode.SingleCharacter)
        {
            return text;
        }

        var enumerator = StringInfo.GetTextElementEnumerator(text);
        return enumerator.MoveNext() ? (string)enumerator.Current : text;
    }

    private static string Truncate(string text, int max)
        => text.Length <= max ? text : text[..max] + "…";
}
