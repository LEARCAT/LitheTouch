using System.Runtime.InteropServices;

namespace HandwritingIme.App.Interop;

/// <summary>
/// SendInput 封装：Unicode 字符注入与 Ctrl+V。
/// 只负责"按键"，上屏策略（走 SendInput 还是剪贴板）在 Core 的 InjectionPolicy 中决策。
/// </summary>
internal static class InputSender
{
    /// <summary>
    /// 逐 UTF-16 单元发送 KEYEVENTF_UNICODE，不依赖输入法，也不会改动用户键盘布局。
    /// 代理对（emoji 等）的两个 code unit 会被系统自动组合。
    /// </summary>
    public static bool SendUnicodeText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var inputs = new NativeMethods.INPUT[text.Length * 2];
        for (var i = 0; i < text.Length; i++)
        {
            inputs[i * 2] = CreateUnicodeInput(text[i], keyUp: false);
            inputs[(i * 2) + 1] = CreateUnicodeInput(text[i], keyUp: true);
        }

        return Send(inputs);
    }

    public static bool SendCtrlV()
    {
        var inputs = new[]
        {
            CreateVirtualKeyInput(NativeMethods.VkControl, keyUp: false),
            CreateVirtualKeyInput(NativeMethods.VkV, keyUp: false),
            CreateVirtualKeyInput(NativeMethods.VkV, keyUp: true),
            CreateVirtualKeyInput(NativeMethods.VkControl, keyUp: true),
        };

        return Send(inputs);
    }

    /// <summary>
    /// 发送一个虚拟键（退格 / 回车等控制键）。这类键不能用 Unicode 字符注入，
    /// 必须用 wVk 才能让目标文本框执行真正的删除 / 换行。
    /// </summary>
    public static bool SendVirtualKey(int virtualKey)
    {
        var inputs = new[]
        {
            CreateVirtualKeyInput(virtualKey, keyUp: false),
            CreateVirtualKeyInput(virtualKey, keyUp: true),
        };

        return Send(inputs);
    }

    private static bool Send(NativeMethods.INPUT[] inputs)
    {
        try
        {
            var size = Marshal.SizeOf<NativeMethods.INPUT>();
            var sent = NativeMethods.SendInput((uint)inputs.Length, inputs, size);
            return sent == inputs.Length;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 模拟 Win+. 打开 Windows 系统表情 / 符号面板。
    /// 面板打开后，用户点选的符号会输入到当前前台窗口——调用前需先把上屏目标设为前台。
    /// </summary>
    public static bool OpenSystemSymbolPanel()
    {
        var inputs = new[]
        {
            CreateVirtualKeyInput(NativeMethods.VkLWin, keyUp: false),
            CreateVirtualKeyInput(NativeMethods.VkOemPeriod, keyUp: false),
            CreateVirtualKeyInput(NativeMethods.VkOemPeriod, keyUp: true),
            CreateVirtualKeyInput(NativeMethods.VkLWin, keyUp: true),
        };

        return Send(inputs);
    }

    private static NativeMethods.INPUT CreateUnicodeInput(char ch, bool keyUp)
    {
        var flags = NativeMethods.KeyeventfUnicode;
        if (keyUp)
        {
            flags |= NativeMethods.KeyeventfKeyUp;
        }

        return new NativeMethods.INPUT
        {
            type = NativeMethods.InputKeyboard,
            U = new NativeMethods.InputUnion
            {
                ki = new NativeMethods.KEYBDINPUT
                {
                    wVk = 0,
                    wScan = ch,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero,
                },
            },
        };
    }

    private static NativeMethods.INPUT CreateVirtualKeyInput(int virtualKey, bool keyUp)
    {
        return new NativeMethods.INPUT
        {
            type = NativeMethods.InputKeyboard,
            U = new NativeMethods.InputUnion
            {
                ki = new NativeMethods.KEYBDINPUT
                {
                    wVk = (ushort)virtualKey,
                    wScan = 0,
                    dwFlags = keyUp ? NativeMethods.KeyeventfKeyUp : 0,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero,
                },
            },
        };
    }
}
