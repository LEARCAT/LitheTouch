using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Services;

/// <summary>TSF 文本服务发来的焦点事件。</summary>
public sealed record TsfFocusEventArgs(uint ProcessId, string Reason);

/// <summary>
/// 主程序与 TSF 组件之间的 UDP 桥接。
///
/// 双向都走 UDP 回环：主程序去掉提权后是中等完整性，而美团收银是高完整性进程，
/// UIPI 会静默丢弃低→高的窗口消息（WM_COPYDATA 报错 5）。UDP socket 不受 UIPI 限制。
///
/// 协议（UTF-8）：
///   TSF → 主程序：HELLO|pid|port     心跳，上报该进程内 TSF 的监听端口
///                 FOCUS|pid|reason   焦点/按键通知
///                 ACK|req|ok|detail  上屏应答
///                 QUERYACK|req|has   焦点查询应答
///   主程序 → TSF：COMMIT|req|pid|text
///                 QUERY|req|pid
///
/// 每个进程内的 TSF 绑定临时端口，靠 HELLO 上报，避免多进程撞端口。
/// </summary>
public sealed class TsfBridge
{
    public const int NotifyUdpPort = 49732;

    private const int RetryCount = 3;
    private const int RetryDelayMs = 180;

    private UdpClient? _listener;
    private CancellationTokenSource? _cancellation;
    private Task? _listenTask;

    private readonly ConcurrentDictionary<uint, IPEndPoint> _endpoints = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<string>> _pending = new();
    private long _requestSeq;

    public event EventHandler<TsfFocusEventArgs>? FocusReceived;

    public void Start()
    {
        if (_listener is not null)
        {
            return;
        }

        _cancellation = new CancellationTokenSource();
        _listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, NotifyUdpPort));
        var token = _cancellation.Token;
        // net48 的 UdpClient 没有 ReceiveAsync(CancellationToken)、Encoding 也没有
        // GetString(ReadOnlySpan<byte>)；用同步 Receive + 短超时轮询，兼容且可取消。
        _listenTask = Task.Run(() =>
        {
            _listener.Client.ReceiveTimeout = 200;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    IPEndPoint remote = new(IPAddress.Loopback, 0);
                    var buffer = _listener.Receive(ref remote);
                    Dispatch(Encoding.UTF8.GetString(buffer, 0, buffer.Length));
                }
                catch (SocketException)
                {
                    // 超时（WouldBlock）属正常轮询，继续。
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    ErrorLog.AppendLine($"TSF 桥接收包异常：{ex.Message}");
                }
            }
        }, token);
    }

    private void Dispatch(string payload)
    {
        var parts = payload.Split(new[] {'|'}, 4);
        if (parts.Length < 2)
        {
            return;
        }

        switch (parts[0])
        {
            case "HELLO":
                if (parts.Length >= 3
                    && uint.TryParse(parts[1], out var helloPid)
                    && int.TryParse(parts[2], out var port)
                    && port > 0 && port <= 65535)
                {
                    _endpoints[helloPid] = new IPEndPoint(IPAddress.Loopback, port);
                }
                break;

            case "FOCUS":
                if (parts.Length >= 3 && uint.TryParse(parts[1], out var focusPid))
                {
                    FocusReceived?.Invoke(this, new TsfFocusEventArgs(focusPid, parts[2]));
                }
                break;

            case "ACK":
            case "QUERYACK":
                if (long.TryParse(parts[1], out var requestId)
                    && _pending.TryRemove(requestId, out var tcs))
                {
                    // 整包作为结果交给调用方解析（ACK 的第 3 段 / QUERYACK 的第 3 段）。
                    tcs.TrySetResult(payload);
                }
                break;
        }
    }

    public void Stop()
    {
        _cancellation?.Cancel();
        _listener?.Close();
        _listener = null;
        _cancellation?.Dispose();
        _cancellation = null;
        _listenTask = null;
        _endpoints.Clear();
        foreach (var tcs in _pending.Values)
        {
            tcs.TrySetResult(string.Empty);
        }
        _pending.Clear();
    }

    /// <summary>
    /// 请求目标进程内的 TSF 把文本写进当前文档。
    /// 返回 false 时调用方必须回退到原有 SendInput / 剪贴板通道。
    /// </summary>
    public bool TryCommit(uint processId, string text)
    {
        if (processId == 0 || string.IsNullOrEmpty(text))
        {
            return false;
        }

        // text 本身允许包含 |，放在最后一段，解析端用 Split('|', 4) 处理。
        var response = Request(processId, $"COMMIT|{{0}}|{processId}|{text}");
        if (string.IsNullOrEmpty(response))
        {
            ErrorLog.AppendLine($"TSF 上屏：pid={processId} 无应答，回退传统通道");
            return false;
        }

        var parts = response.Split(new[] {'|'}, 4);
        var committed = parts.Length >= 3 && parts[2] == "1";
        ErrorLog.AppendLine($"TSF 上屏：pid={processId} 成功={committed} {response}");
        return committed;
    }

    /// <summary>
    /// 询问目标进程内的 TSF 当前是否存在输入上下文，用于点击时判断是否弹板。
    /// 同步等待，调用方在后台线程使用。
    /// </summary>
    public bool QueryFocus(uint processId)
    {
        if (processId == 0)
        {
            return false;
        }

        var response = Request(processId, $"QUERY|{{0}}|{processId}");
        if (string.IsNullOrEmpty(response))
        {
            return false;
        }

        var parts = response.Split(new[] {'|'}, 3);
        return parts.Length >= 3 && parts[2] == "1";
    }

    private string? Request(uint processId, string template)
    {
        if (!_endpoints.TryGetValue(processId, out var endpoint) || _listener is null)
        {
            return null;
        }

        var requestId = Interlocked.Increment(ref _requestSeq);
        var payload = string.Format(template, requestId);
        var bytes = Encoding.UTF8.GetBytes(payload);
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[requestId] = tcs;

        try
        {
            for (var attempt = 0; attempt < RetryCount; attempt++)
            {
                try
                {
                    _listener.Send(bytes, bytes.Length, endpoint);
                }
                catch (Exception ex)
                {
                    ErrorLog.AppendLine($"TSF 请求发送失败 pid={processId}：{ex.Message}");
                    return null;
                }

                try
                {
                    if (tcs.Task.Wait(TimeSpan.FromMilliseconds(RetryDelayMs)))
                    {
                        return tcs.Task.Result;
                    }
                }
                catch (Exception)
                {
                    return null;
                }
            }

            return null;
        }
        finally
        {
            _pending.TryRemove(requestId, out _);
        }
    }
}
