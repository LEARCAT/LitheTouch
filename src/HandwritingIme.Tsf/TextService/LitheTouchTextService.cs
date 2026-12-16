using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using HandwritingIme.Tsf.Com;

namespace HandwritingIme.Tsf.TextService;

/// <summary>
/// 轻格手写的 TSF 文本服务。
///
/// 第一版只做两件事：
/// 1. 通过 TSF 焦点/按键事件通知主程序弹板（绕开 UIA / caret 探测不到的 Qt、Java 自绘输入框）；
/// 2. 主程序写字完成后，把文本交给当前文本服务，由 ITfInsertAtSelection 写进 TSF 文档。
///
/// 不拦截按键、不做 composition、不改语言栏状态：这样对宿主程序侵入最小，先验证兼容性。
/// </summary>
[ComVisible(true)]
[Guid(TsfGuids.TextServiceClsidText)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class LitheTouchTextService : ITfTextInputProcessor, ITfKeyEventSink
{
    private static readonly ConcurrentDictionary<IntPtr, LitheTouchTextService> Windows = new();
    private static readonly WndProcDelegate StaticWndProc = OnWindowMessage;

    private IntPtr _threadMgr;
    private IntPtr _keystrokeMgr;
    private uint _clientId;
    private IntPtr _context;
    private IntPtr _hwnd;
    private ushort _windowClassAtom;
    private bool _activated;
    private bool _keySinkAdvised;
    private long _lastKeyNotify;
    private TsfUdpChannel? _udp;

    public int Activate(IntPtr threadMgr, uint clientId)
    {
        if (_activated)
        {
            return HResults.S_OK;
        }

        _threadMgr = threadMgr;
        _clientId = clientId;
        TsfLog.Write("Activate", $"threadMgr={threadMgr} clientId={clientId}");

        try
        {
            EnsureMessageWindow();
            StartUdpChannel();
            AdviseKeySink();
            _activated = true;
            TsfLog.Write("Activate", "activated");
        }
        catch (Exception ex)
        {
            // 文本服务初始化失败不能让宿主进程崩溃；降级成“不拦截、不上屏”。
            TsfLog.Write("Activate", $"failed: {ex.GetType().Name}: {ex.Message}");
            Cleanup();
        }

        return HResults.S_OK;
    }

    public int Deactivate()
    {
        TsfLog.Write("Deactivate", "entered");
        Cleanup();
        return HResults.S_OK;
    }

    // ---- ITfKeyEventSink ----

    public int OnSetFocus(int foreground)
    {
        if (foreground != 0)
        {
            NotifyMainApp("setfocus");
        }
        return HResults.S_OK;
    }

    /// <summary>
    /// 焦点查询：目标进程里的 TSF 只要拿到过文档上下文，就认为点击点附近存在可输入区域。
    /// 用当前线程管理器实时取上下文，不依赖按键事件（Java AWT 不触发 keystroke sink）。
    /// </summary>
    private bool QueryHasInputContext()
    {
        var context = GetCurrentContext();
        if (context == IntPtr.Zero)
        {
            return _context != IntPtr.Zero;
        }

        Marshal.Release(context);
        return true;
    }

    public int OnTestKeyDown(IntPtr context, IntPtr wParam, IntPtr lParam, out int eaten)
    {
        KeepContext(context);
        eaten = 0;
        return HResults.S_OK;
    }

    public int OnKeyDown(IntPtr context, IntPtr wParam, IntPtr lParam, out int eaten)
    {
        KeepContext(context);
        eaten = 0;
        NotifyThrottled("keydown");
        return HResults.S_OK;
    }

    public int OnTestKeyUp(IntPtr context, IntPtr wParam, IntPtr lParam, out int eaten)
    {
        eaten = 0;
        return HResults.S_OK;
    }

    public int OnKeyUp(IntPtr context, IntPtr wParam, IntPtr lParam, out int eaten)
    {
        eaten = 0;
        return HResults.S_OK;
    }

    public int OnPreservedKey(IntPtr context, ref Guid guid, out int eaten)
    {
        eaten = 0;
        return HResults.S_OK;
    }

    // ---- TSF sink 注册 ----

    private void AdviseKeySink()
    {
        if (_threadMgr == IntPtr.Zero)
        {
            return;
        }

        var iid = TsfGuids.IID_ITfKeystrokeMgr;
        var hr = NativeCom.QueryInterface(_threadMgr, iid, out _keystrokeMgr);
        TsfLog.Write("AdviseKeySink", $"QI keystrokeMgr hr=0x{hr:X8} ptr={_keystrokeMgr}");
        if (hr != HResults.S_OK || _keystrokeMgr == IntPtr.Zero)
        {
            _keystrokeMgr = IntPtr.Zero;
            return;
        }

        var sinkPtr = IntPtr.Zero;
        try
        {
            // 必须传 ITfKeyEventSink 接口指针；传 IUnknown 会让宿主按错误的 vtable 回调。
            sinkPtr = Marshal.GetComInterfaceForObject(this, typeof(ITfKeyEventSink));
            var advise = NativeCom.GetMethod<AdviseKeyEventSinkDelegate>(_keystrokeMgr, 0);
            var result = advise(_keystrokeMgr, _clientId, sinkPtr, 1);
            _keySinkAdvised = result == HResults.S_OK;
            TsfLog.Write("AdviseKeySink", $"AdviseKeyEventSink hr=0x{result:X8} advised={_keySinkAdvised}");
        }
        finally
        {
            if (sinkPtr != IntPtr.Zero)
            {
                Marshal.Release(sinkPtr);
            }
        }
    }

    private void UnadviseKeySink()
    {
        if (_keystrokeMgr != IntPtr.Zero && _keySinkAdvised)
        {
            try
            {
                var unadvise = NativeCom.GetMethod<UnadviseKeyEventSinkDelegate>(_keystrokeMgr, 1);
                unadvise(_keystrokeMgr, _clientId);
            }
            catch (Exception ex)
            {
                TsfLog.Write("UnadviseKeySink", ex.Message);
            }
        }

        _keySinkAdvised = false;
        if (_keystrokeMgr != IntPtr.Zero)
        {
            Marshal.Release(_keystrokeMgr);
            _keystrokeMgr = IntPtr.Zero;
        }
    }

    private void KeepContext(IntPtr context)
    {
        if (context == IntPtr.Zero || context == _context)
        {
            return;
        }

        if (_context != IntPtr.Zero)
        {
            Marshal.Release(_context);
        }

        _context = context;
        Marshal.AddRef(_context);
    }

    // ---- 主程序 ↔ TSF IPC ----

    private void NotifyThrottled(string reason)
    {
        var now = NmCompat.TickCount64;
        if (now - _lastKeyNotify < 700)
        {
            return;
        }

        _lastKeyNotify = now;
        NotifyMainApp(reason);
    }

    private void StartUdpChannel()
    {
        if (_udp is not null)
        {
            return;
        }

        _udp = new TsfUdpChannel(TsfGuids.NotifyUdpPort, (uint)NmCompat.ProcessId)
        {
            CommitHandler = text => CommitText(text),
            QueryHandler = QueryHasInputContext,
        };
        _udp.Start();
    }

    private void NotifyMainApp(string reason) => _udp?.NotifyFocus(reason);

    private static IntPtr OnWindowMessage(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == TsfGuids.WmCopyData && Windows.TryGetValue(hWnd, out var service))
        {
            try
            {
                var data = Marshal.PtrToStructure<CopyDataStruct>(lParam);
                if (data.Handle == TsfGuids.CopyDataHandshake && data.Data != IntPtr.Zero && data.Size > 0)
                {
                    var payload = Marshal.PtrToStringUni(data.Data, data.Size / 2)?.TrimEnd('\0') ?? string.Empty;
                    return service.TryCommitFromPayload(payload) ? TsfGuids.CopyDataHandshake : IntPtr.Zero;
                }
            }
            catch (Exception ex)
            {
                TsfLog.Write("WndProc", ex.Message);
            }
        }

        return DefWindowProcW(hWnd, message, wParam, lParam);
    }

    private bool TryCommitFromPayload(string payload)
    {
        // LITETOUCH1|目标进程ID|文本（文本本身允许包含 |）。
        var parts = payload.Split(new[] {'|'}, 3);
        if (parts.Length != 3
            || !string.Equals(parts[0], TsfGuids.CommitPrefix, StringComparison.Ordinal)
            || !uint.TryParse(parts[1], out var targetPid)
            || targetPid != (uint)NmCompat.ProcessId
            || string.IsNullOrEmpty(parts[2]))
        {
            return false;
        }

        return CommitText(parts[2]) == HResults.S_OK;
    }

    /// <summary>
    /// 从 ITfThreadMgr::GetFocus → ITfDocumentMgr::GetTop 取当前输入上下文。
    /// 只声明到需要的 vtable 槽位，前面方法按 msctf.h 顺序保留。
    /// </summary>
    private IntPtr GetCurrentContext()
    {
        if (_threadMgr == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        try
        {
            // ITfThreadMgr: Activate(0) → Deactivate(1) → CreateDocumentMgr(2)
            // → EnumDocumentMgrs(3) → GetFocus(4)。
            var getFocus = NativeCom.GetMethod<GetFocusDelegate>(_threadMgr, 4);
            var hrFocus = getFocus(_threadMgr, out var documentManager);
            if (hrFocus != HResults.S_OK || documentManager == IntPtr.Zero)
            {
                TsfLog.Write("GetCurrentContext", $"GetFocus hr=0x{hrFocus:X8}");
                return IntPtr.Zero;
            }

            try
            {
                var getTop = NativeCom.GetMethod<GetTopDelegate>(documentManager, 3);
                var hrTop = getTop(documentManager, out var context);
                TsfLog.Write("GetCurrentContext", $"GetTop hr=0x{hrTop:X8} context={context}");
                return hrTop == HResults.S_OK ? context : IntPtr.Zero;
            }
            finally
            {
                Marshal.Release(documentManager);
            }
        }
        catch (Exception ex)
        {
            TsfLog.Write("GetCurrentContext", $"exception: {ex.GetType().Name}: {ex.Message}");
            return IntPtr.Zero;
        }
    }

    private int CommitText(string text)
    {
        // 用户可能点进输入框后直接写字，TSF 还没收到任何按键事件。
        // 先从线程管理器取当前文档上下文；取不到才用按键时缓存的上一个上下文。
        var current = GetCurrentContext();
        if (current != IntPtr.Zero)
        {
            KeepContext(current);
            Marshal.Release(current);
        }

        if (_context == IntPtr.Zero)
        {
            TsfLog.Write("CommitText", "no TSF context");
            return HResults.E_FAIL;
        }

        var iid = TsfGuids.IID_ITfInsertAtSelection;
        var hrQi = NativeCom.QueryInterface(_context, iid, out var insert);
        if (hrQi != HResults.S_OK || insert == IntPtr.Zero)
        {
            TsfLog.Write("CommitText", $"QI ITfInsertAtSelection failed hr=0x{hrQi:X8}");
            return HResults.E_FAIL;
        }

        var session = new CommitEditSession(insert, text);
        var sessionPtr = IntPtr.Zero;
        try
        {
            sessionPtr = Marshal.GetComInterfaceForObject(session, typeof(ITfEditSession));
            var request = NativeCom.GetMethod<RequestEditSessionDelegate>(_context, 0);
            var hr = request(
                _context,
                _clientId,
                sessionPtr,
                TsfGuids.TfEsSyncReadWrite,
                out var sessionResult);

            var ok = hr >= 0 && sessionResult >= 0 && session.Success;
            TsfLog.Write("CommitText", $"RequestEditSession hr=0x{hr:X8} sessionHr=0x{sessionResult:X8} ok={ok}");
            return ok ? HResults.S_OK : HResults.E_FAIL;
        }
        catch (Exception ex)
        {
            TsfLog.Write("CommitText", $"exception: {ex.GetType().Name}: {ex.Message}");
            return HResults.E_FAIL;
        }
        finally
        {
            if (sessionPtr != IntPtr.Zero)
            {
                Marshal.Release(sessionPtr);
            }
            Marshal.Release(insert);
        }
    }

    // ---- 隐藏窗口：接收主程序的 WM_COPYDATA 上屏请求 ----

    private void EnsureMessageWindow()
    {
        if (_hwnd != IntPtr.Zero)
        {
            return;
        }

        var className = $"{TsfGuids.WindowClassPrefix}{NmCompat.ProcessId}";
        var instance = GetModuleHandleW(null);
        var windowClass = new WindowClassEx
        {
            Size = (uint)Marshal.SizeOf<WindowClassEx>(),
            Style = 0,
            WndProc = Marshal.GetFunctionPointerForDelegate(StaticWndProc),
            Instance = instance,
            ClassName = className,
        };

        _windowClassAtom = RegisterClassExW(ref windowClass);
        if (_windowClassAtom == 0)
        {
            var error = Marshal.GetLastWin32Error();
            // 1410 = ERROR_CLASS_ALREADY_EXISTS，同一进程多次激活时正常。
            if (error != 1410)
            {
                throw new InvalidOperationException($"注册 TSF 消息窗口类失败，Win32Error={error}");
            }
        }

        _hwnd = CreateWindowExW(
            0x08000000 | 0x00000080, // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            className,
            className,
            0x80000000, // WS_POPUP
            0, 0, 0, 0,
            IntPtr.Zero,
            IntPtr.Zero,
            instance,
            IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            throw new InvalidOperationException($"创建 TSF 消息窗口失败，Win32Error={Marshal.GetLastWin32Error()}");
        }

        Windows[_hwnd] = this;
        TsfLog.Write("EnsureMessageWindow", $"hwnd={_hwnd} class={className}");
    }

    private void DestroyMessageWindow()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        Windows.TryRemove(_hwnd, out _);
        DestroyWindow(_hwnd);
        _hwnd = IntPtr.Zero;
    }

    private void Cleanup()
    {
        UnadviseKeySink();
        _udp?.Dispose();
        _udp = null;
        if (_context != IntPtr.Zero)
        {
            Marshal.Release(_context);
            _context = IntPtr.Zero;
        }
        DestroyMessageWindow();
        _threadMgr = IntPtr.Zero;
        _clientId = 0;
        _activated = false;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int AdviseKeyEventSinkDelegate(IntPtr self, uint clientId, IntPtr sink, int foreground);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UnadviseKeyEventSinkDelegate(IntPtr self, uint clientId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetFocusDelegate(IntPtr self, out IntPtr documentManager);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetTopDelegate(IntPtr self, out IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RequestEditSessionDelegate(
        IntPtr self,
        uint clientId,
        IntPtr editSession,
        uint flags,
        out int sessionResult);

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyDataStruct
    {
        public IntPtr Handle;
        public int Size;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClassEx
    {
        public uint Size;
        public uint Style;
        public IntPtr WndProc;
        public int ClassExtra;
        public int WindowExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public string? MenuName;
        public string ClassName;
        public IntPtr SmallIcon;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClassExW", SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WindowClassEx windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW", SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint extendedStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr parameter);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetModuleHandleW", SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);

    /// <summary>在写会话里真正插入文本；不建 composition，避免影响宿主既有输入状态。</summary>
    private sealed class CommitEditSession : ITfEditSession
    {
        private readonly IntPtr _insert;
        private readonly string _text;

        public CommitEditSession(IntPtr insert, string text)
        {
            _insert = insert;
            _text = text;
        }

        public bool Success { get; private set; }

        public int DoEditSession(uint editCookie)
        {
            var textPtr = IntPtr.Zero;
            var range = IntPtr.Zero;
            try
            {
                var insertText = NativeCom.GetMethod<InsertTextAtSelectionDelegate>(_insert, 0);
                textPtr = Marshal.StringToHGlobalUni(_text);
                var hr = insertText(_insert, editCookie, TsfGuids.TfIasDefault, textPtr, _text.Length, out range);
                Success = hr >= 0;
                TsfLog.Write("CommitEditSession", $"InsertTextAtSelection hr=0x{hr:X8} cch={_text.Length}");
                return hr;
            }
            catch (Exception ex)
            {
                TsfLog.Write("CommitEditSession", $"exception: {ex.GetType().Name}: {ex.Message}");
                return HResults.E_FAIL;
            }
            finally
            {
                if (range != IntPtr.Zero)
                {
                    Marshal.Release(range);
                }
                if (textPtr != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(textPtr);
                }
            }
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int InsertTextAtSelectionDelegate(
            IntPtr self,
            uint editCookie,
            uint flags,
            IntPtr text,
            int length,
            out IntPtr range);
    }
}
