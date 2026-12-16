using System.Runtime.InteropServices;

namespace HandwritingIme.Tsf.Com;

/// <summary>文本服务生命周期接口，由系统 TSF 调用。</summary>
[ComImport]
[Guid("aa80e7f7-2021-11d2-93e0-0060b067b86e")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ITfTextInputProcessor
{
    [PreserveSig]
    int Activate(IntPtr threadMgr, uint clientId);

    [PreserveSig]
    int Deactivate();
}

/// <summary>
/// 文本服务暴露给 TSF 的按键接收器。
/// 方法顺序必须与 msctf.h 一致：OnSetFocus → TestKeyDown → KeyDown → TestKeyUp → KeyUp → PreservedKey。
/// </summary>
[ComVisible(true)]
[ComImport]
[Guid("aa80e7f5-2021-11d2-93e0-0060b067b86e")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ITfKeyEventSink
{
    [PreserveSig]
    int OnSetFocus(int foreground);

    [PreserveSig]
    int OnTestKeyDown(IntPtr context, IntPtr wParam, IntPtr lParam, out int eaten);

    [PreserveSig]
    int OnKeyDown(IntPtr context, IntPtr wParam, IntPtr lParam, out int eaten);

    [PreserveSig]
    int OnTestKeyUp(IntPtr context, IntPtr wParam, IntPtr lParam, out int eaten);

    [PreserveSig]
    int OnKeyUp(IntPtr context, IntPtr wParam, IntPtr lParam, out int eaten);

    [PreserveSig]
    int OnPreservedKey(IntPtr context, ref Guid guid, out int eaten);
}

/// <summary>TSF 在持有写 cookie 时回调的编辑会话。</summary>
[ComVisible(true)]
[ComImport]
[Guid("aa80e803-2021-11d2-93e0-0060b067b86e")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ITfEditSession
{
    [PreserveSig]
    int DoEditSession(uint editCookie);
}

/// <summary>按键管理器；ITfKeyEventSink 必须通过它挂接。</summary>
[ComImport]
[Guid("aa80e7f0-2021-11d2-93e0-0060b067b86e")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ITfKeystrokeMgr
{
    [PreserveSig]
    int AdviseKeyEventSink(uint clientId, IntPtr sink, int foreground);

    [PreserveSig]
    int UnadviseKeyEventSink(uint clientId);
}

/// <summary>注册/卸载文本服务与语言 profile 用。</summary>
[ComImport]
[Guid("1f02b6c5-7842-4ee6-8a0b-9a24183a95ca")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ITfInputProcessorProfiles
{
    [PreserveSig]
    int Register(IntPtr clsid);

    [PreserveSig]
    int Unregister(IntPtr clsid);

    [PreserveSig]
    int AddLanguageProfile(
        IntPtr clsid,
        ushort langId,
        IntPtr profileGuid,
        IntPtr description,
        int descriptionLength,
        IntPtr iconFile,
        int iconFileLength,
        uint iconIndex);

    [PreserveSig]
    int RemoveLanguageProfile(IntPtr clsid, ushort langId, IntPtr profileGuid);
}

/// <summary>把文本服务登记到键盘类别，语言栏才会列出它。</summary>
[ComImport]
[Guid("c3acefb5-f69d-4905-938f-fcadcf4be830")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ITfCategoryMgr
{
    [PreserveSig]
    int RegisterCategory(IntPtr clsid, IntPtr categoryId, IntPtr guid);

    [PreserveSig]
    int UnregisterCategory(IntPtr clsid, IntPtr categoryId, IntPtr guid);
}
