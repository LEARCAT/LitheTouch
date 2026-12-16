using HandwritingIme.Core.Services;

namespace HandwritingIme.Core.Models;

/// <summary>修饰键（数值与 Win32 的 MOD_* 常量一致，便于 Interop 直接使用）。</summary>
[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Win = 0x0008,
}

/// <summary>
/// 一个全局热键：修饰键 + 主键虚拟键码（VK）。
/// 不放任何 P/Invoke 逻辑，纯数据，方便单元测试与序列化。
/// </summary>
public sealed record HotkeyGesture(HotkeyModifiers Modifiers, int VirtualKey)
{
    public bool HasModifier => Modifiers != HotkeyModifiers.None;

    public override string ToString() => HotkeyParser.Format(this);
}
