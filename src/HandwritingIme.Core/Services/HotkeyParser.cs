using System.Text;
using HandwritingIme.Core.Models;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 热键文本解析/格式化。纯逻辑，不依赖 Win32；虚拟键码使用 Win32 VK 数值，
/// 以便 Interop 层直接调用 RegisterHotKey。
/// </summary>
public static class HotkeyParser
{
    /// <summary>具名键 → 虚拟键码。</summary>
    public static readonly IReadOnlyDictionary<string, int> NamedKeys =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Space"] = 0x20,
            ["Enter"] = 0x0D,
            ["Return"] = 0x0D,
            ["Tab"] = 0x09,
            ["Esc"] = 0x1B,
            ["Escape"] = 0x1B,
            ["Backspace"] = 0x08,
            ["Insert"] = 0x2D,
            ["Delete"] = 0x2E,
            ["Del"] = 0x2E,
            ["Home"] = 0x24,
            ["End"] = 0x23,
            ["PageUp"] = 0x21,
            ["PgUp"] = 0x21,
            ["PageDown"] = 0x22,
            ["PgDn"] = 0x22,
            ["Left"] = 0x25,
            ["Up"] = 0x26,
            ["Right"] = 0x27,
            ["Down"] = 0x28,
            ["`"] = 0xC0,
            ["OemTilde"] = 0xC0,
            ["-"] = 0xBD,
            ["OemMinus"] = 0xBD,
            ["="] = 0xBB,
            ["OemPlus"] = 0xBB,
            [","] = 0xBC,
            ["OemComma"] = 0xBC,
            ["."] = 0xBE,
            ["OemPeriod"] = 0xBE,
            ["/"] = 0xBF,
            ["OemQuestion"] = 0xBF,
            [";"] = 0xBA,
            ["OemSemicolon"] = 0xBA,
            ["'"] = 0xDE,
            ["OemQuotes"] = 0xDE,
            ["["] = 0xDB,
            ["OemOpenBrackets"] = 0xDB,
            ["]"] = 0xDD,
            ["OemCloseBrackets"] = 0xDD,
            ["\\"] = 0xDC,
            ["OemBackslash"] = 0xDC,
        };

    /// <summary>虚拟键码 → 规范展示名称（同一虚拟键可能有多个别名，这里固定取一个）。</summary>
    private static readonly IReadOnlyDictionary<int, string> PreferredKeyNames =
        new Dictionary<int, string>
        {
            [0x20] = "Space",
            [0x0D] = "Enter",
            [0x09] = "Tab",
            [0x1B] = "Esc",
            [0x08] = "Backspace",
            [0x2D] = "Insert",
            [0x2E] = "Delete",
            [0x24] = "Home",
            [0x23] = "End",
            [0x21] = "PageUp",
            [0x22] = "PageDown",
            [0x25] = "Left",
            [0x26] = "Up",
            [0x27] = "Right",
            [0x28] = "Down",
            [0xC0] = "`",
            [0xBD] = "-",
            [0xBB] = "=",
            [0xBC] = ",",
            [0xBE] = ".",
            [0xBF] = "/",
            [0xBA] = ";",
            [0xDE] = "'",
            [0xDB] = "[",
            [0xDD] = "]",
            [0xDC] = "\\",
        };

    /// <summary>解析失败时的统一异常类型，便于 UI 层提示。</summary>
    public sealed class HotkeyParseException : Exception
    {
        public HotkeyParseException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// 解析形如 "Ctrl+Alt+H"、"ctrl + shift + f9" 的热键文本。
    /// 规则：至少一个修饰键 + 且仅一个主键。
    /// </summary>
    public static bool TryParse(string? text, out HotkeyGesture? gesture, out string? error)
    {
        gesture = null;
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "热键不能为空";
            return false;
        }

        var modifiers = HotkeyModifiers.None;
        var virtualKey = 0;
        var keyCount = 0;

        var tokens = text.Split(new[] { '+', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            error = "热键格式无效";
            return false;
        }

        foreach (var token in tokens)
        {
            switch (token.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= HotkeyModifiers.Control;
                    continue;
                case "alt":
                    modifiers |= HotkeyModifiers.Alt;
                    continue;
                case "shift":
                    modifiers |= HotkeyModifiers.Shift;
                    continue;
                case "win":
                case "windows":
                case "meta":
                    modifiers |= HotkeyModifiers.Win;
                    continue;
            }

            if (!TryParseKey(token, out var vk))
            {
                error = $"无法识别的按键：{token}";
                return false;
            }

            keyCount++;
            virtualKey = vk;
        }

        if (keyCount != 1)
        {
            error = keyCount == 0 ? "热键缺少主键（例如 H、F9）" : "热键只能包含一个主键";
            return false;
        }

        if (modifiers == HotkeyModifiers.None)
        {
            error = "全局热键至少需要一个修饰键（Ctrl / Alt / Shift / Win）";
            return false;
        }

        gesture = new HotkeyGesture(modifiers, virtualKey);
        return true;
    }

    public static bool TryParse(string? text, out HotkeyGesture? gesture) => TryParse(text, out gesture, out _);

    public static HotkeyGesture Parse(string text)
    {
        if (!TryParse(text, out var gesture, out var error) || gesture is null)
        {
            throw new HotkeyParseException(error ?? "热键格式无效");
        }

        return gesture;
    }

    /// <summary>把热键格式化为规范文本（Ctrl+Alt+H）。</summary>
    public static string Format(HotkeyGesture gesture)
    {
        NmCompat.ThrowIfNull(gesture);

        var sb = new StringBuilder();
        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Control))
        {
            sb.Append("Ctrl+");
        }

        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            sb.Append("Alt+");
        }

        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            sb.Append("Shift+");
        }

        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Win))
        {
            sb.Append("Win+");
        }

        sb.Append(GetKeyName(gesture.VirtualKey));
        return sb.ToString();
    }

    /// <summary>虚拟键码 → 展示名称（优先使用单字母/数字，其次具名键，最后 VK 十六进制）。</summary>
    public static string GetKeyName(int virtualKey)
    {
        if (virtualKey is >= 0x41 and <= 0x5A)
        {
            return ((char)virtualKey).ToString();
        }

        if (virtualKey is >= 0x30 and <= 0x39)
        {
            return ((char)virtualKey).ToString();
        }

        if (virtualKey is >= 0x70 and <= 0x87)
        {
            return $"F{virtualKey - 0x70 + 1}";
        }

        if (PreferredKeyNames.TryGetValue(virtualKey, out var preferred))
        {
            return preferred;
        }

        return $"0x{virtualKey:X2}";
    }

    /// <summary>两个热键是否等价（用于检测设置冲突）。</summary>
    public static bool AreEquivalent(HotkeyGesture a, HotkeyGesture b)
        => a.VirtualKey == b.VirtualKey && a.Modifiers == b.Modifiers;

    private static bool TryParseKey(string token, out int virtualKey)
    {
        virtualKey = 0;

        if (token.Length == 1)
        {
            var ch = char.ToUpperInvariant(token[0]);
            if (ch is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                virtualKey = ch;
                return true;
            }
        }

        if (token.Length is >= 2 and <= 3 && (token[0] is 'f' or 'F') &&
            NmCompat.TryParseInt(token.Substring(1), out var fn) && fn is >= 1 and <= 24)
        {
            virtualKey = 0x70 + fn - 1;
            return true;
        }

        if (NamedKeys.TryGetValue(token, out var named))
        {
            virtualKey = named;
            return true;
        }

        return false;
    }
}
