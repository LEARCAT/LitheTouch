using System.Runtime.InteropServices;

namespace HandwritingIme.Tsf.Com;

/// <summary>
/// TSF / COM 所需的固定 GUID 与协议常量。
/// 这些值来自 Windows SDK（msctf.h）和我们自己分配的产品 CLSID / Profile GUID。
/// </summary>
internal static class TsfGuids
{
    // GuidAttribute 只接受不带花括号的字符串；注册表路径另用带花括号的版本。
    public const string TextServiceClsidText = "54E51057-6058-45AC-80C3-0497FFEED7C1";
    public const string TextServiceProfileText = "1A9DAEAC-B442-47A5-A69C-B3DE5CC0259D";
    public const string TextServiceClsidRegistry = "{" + TextServiceClsidText + "}";
    public const string TextServiceProfileRegistry = "{" + TextServiceProfileText + "}";

    public static readonly Guid TextServiceClsid = new(TextServiceClsidText);
    public static readonly Guid TextServiceProfile = new(TextServiceProfileText);

    // Windows 系统接口 / 类。
    public static readonly Guid IID_ITfTextInputProcessor = new("aa80e7f7-2021-11d2-93e0-0060b067b86e");
    public static readonly Guid IID_ITfKeyEventSink = new("aa80e7f5-2021-11d2-93e0-0060b067b86e");
    public static readonly Guid IID_ITfKeystrokeMgr = new("aa80e7f0-2021-11d2-93e0-0060b067b86e");
    public static readonly Guid IID_ITfEditSession = new("aa80e803-2021-11d2-93e0-0060b067b86e");
    public static readonly Guid IID_ITfInsertAtSelection = new("55ce16ba-3014-41c1-9ceb-fade1446ac6c");
    public static readonly Guid IID_ITfInputProcessorProfiles = new("1f02b6c5-7842-4ee6-8a0b-9a24183a95ca");
    public static readonly Guid IID_ITfCategoryMgr = new("c3acefb5-f69d-4905-938f-fcadcf4be830");

    public static readonly Guid CLSID_TF_InputProcessorProfiles = new("33c53a50-f456-4884-b049-85fd643ecfed");

    // GUID_TFCAT_TIP_KEYBOARD：让 TSF 把本服务当作键盘输入法列出。
    public static readonly Guid GUID_TFCAT_TIP_KEYBOARD = new("34745c63-b2f0-4784-8b67-5e12c8701a31");

    public const ushort LangIdZhCn = 0x0804;

    // TF_ES_SYNC | TF_ES_READWRITE。
    public const uint TfEsSyncReadWrite = 1u | 6u;

    // TF_IAS_*：0 表示直接替换当前选区并写入。
    public const uint TfIasDefault = 0u;

    // 与主程序约定的 IPC 常量。
    public const int NotifyUdpPort = 49732;
    public const string WindowClassPrefix = "LitheTouch.Tsf.";
    public const uint WmCopyData = 0x004A;
    public static readonly IntPtr CopyDataHandshake = new(1);
    public const string CommitPrefix = "LITETOUCH1";
}

internal static class HResults
{
    public const int S_OK = 0;
    public const int E_FAIL = unchecked((int)0x80004005);
    public const int E_INVALIDARG = unchecked((int)0x80070057);
    public const int E_NOINTERFACE = unchecked((int)0x80004002);
}
