using System.Net;
using System.Net.Sockets;
using System.Text;
using HandwritingIme.Tsf.Com;

namespace HandwritingIme.Tsf.TextService;

/// <summary>
/// TSF 文本服务与主程序之间的 UDP 通道。
///
/// 为什么不用 WM_COPYDATA：主程序去掉提权后是中等完整性，美团收银是高完整性进程，
/// UIPI 会静默丢弃低→高的窗口消息（SendMessage 返回 5/Access denied）。
/// UDP 回环不受 UIPI 限制，且 TSF 组件本身运行在目标进程内部，写入文档是进程内调用。
///
/// 端口发现：本机绑定临时端口（port 0），定时把 HELLO|pid|port 发到主程序固定端口。
/// 这样多个进程各自激活 TSF 时不会撞端口，主程序也不需要扫描。
/// </summary>
internal sealed class TsfUdpChannel : IDisposable
{
    private readonly int _mainPort;
    private readonly uint _pid;
    private UdpClient? _socket;
    private CancellationTokenSource? _cancellation;
    private Task? _receiveTask;
    private Timer? _heartbeat;
    private int _localPort;

    /// <summary>收到 COMMIT 时调用，返回 HResults.S_OK / E_FAIL。</summary>
    public Func<string, int>? CommitHandler { get; set; }

    /// <summary>收到 QUERY 时调用，返回当前是否有可用的输入上下文。</summary>
    public Func<bool>? QueryHandler { get; set; }

    public TsfUdpChannel(int mainPort, uint pid)
    {
        _mainPort = mainPort;
        _pid = pid;
    }

    public void Start()
    {
        if (_socket is not null)
        {
            return;
        }

        _socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        _localPort = ((IPEndPoint)_socket.Client.LocalEndPoint!).Port;
        _cancellation = new CancellationTokenSource();
        _receiveTask = Task.Run(() => ReceiveLoopAsync(_cancellation.Token));

        // 立即上报一次，之后每秒心跳：主程序晚启动或重启后也能重新发现端口。
        SendHello();
        _heartbeat = new Timer(_ => SendHello(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        TsfLog.Write("TsfUdpChannel", $"started pid={_pid} port={_localPort}");
    }

    private Task ReceiveLoopAsync(CancellationToken token)
    {
        // net48 的 UdpClient 没有 ReceiveAsync(CancellationToken)，也没有
        // Encoding.GetString(ReadOnlySpan<byte>)。放到后台线程用同步 Receive + 短超时轮询，
        // 既兼容 net48 又能响应取消；收到包后走字节数组重载解码。
        return Task.Run(() =>
        {
            _socket!.Client.ReceiveTimeout = 200;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    IPEndPoint remote = new(IPAddress.Loopback, 0);
                    var buffer = _socket.Receive(ref remote);
                    var payload = Encoding.UTF8.GetString(buffer, 0, buffer.Length);
                    var parts = payload.Split(new[] {'|'}, 4);
                    if (parts.Length < 2)
                    {
                        continue;
                    }

                    if (string.Equals(parts[0], "COMMIT", StringComparison.Ordinal) && parts.Length >= 4)
                    {
                        // COMMIT|requestId|pid|text（text 本身允许包含 |）。
                        if (!uint.TryParse(parts[2], out var targetPid) || targetPid != _pid)
                        {
                            continue;
                        }

                        var requestId = parts[1];
                        var text = parts[3];
                        var hr = CommitHandler?.Invoke(text) ?? HResults.E_FAIL;
                        Send($"ACK|{requestId}|{(hr == HResults.S_OK ? 1 : 0)}|hr=0x{hr:X8}");
                    }
                    else if (string.Equals(parts[0], "QUERY", StringComparison.Ordinal))
                    {
                        var hasContext = QueryHandler?.Invoke() ?? false;
                        Send($"QUERYACK|{parts[1]}|{(hasContext ? 1 : 0)}");
                    }
                }
                catch (SocketException)
                {
                    // 超时（WouldBlock）属正常轮询，继续；其它错误短暂等待避免忙等。
                    if (!token.IsCancellationRequested)
                    {
                        Thread.Sleep(20);
                    }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    TsfLog.Write("ReceiveLoop", ex.Message);
                }
            }
        }, token);
    }

    private void SendHello() => Send($"HELLO|{_pid}|{_localPort}");

    /// <summary>把焦点/按键通知发给主程序（旧 FOCUS 包格式保持不变）。</summary>
    public void NotifyFocus(string reason) => Send($"FOCUS|{_pid}|{reason}");

    private void Send(string payload)
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(payload);
            _socket?.Send(bytes, bytes.Length, new IPEndPoint(IPAddress.Loopback, _mainPort));
        }
        catch (Exception ex)
        {
            // 主程序可能没启动；UDP 发送失败不影响文本服务本身。
            TsfLog.Write("Send", ex.Message);
        }
    }

    public void Dispose()
    {
        _heartbeat?.Dispose();
        _heartbeat = null;
        _cancellation?.Cancel();
        _socket?.Close();
        _socket = null;
        try
        {
            _receiveTask?.Wait(TimeSpan.FromMilliseconds(300));
        }
        catch (Exception)
        {
            // 任务可能随 socket 关闭立即退出。
        }
        _cancellation?.Dispose();
        _cancellation = null;
        _receiveTask = null;
    }
}
