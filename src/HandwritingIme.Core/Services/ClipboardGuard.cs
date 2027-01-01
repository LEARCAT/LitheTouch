namespace HandwritingIme.Core.Services;

/// <summary>
/// 剪贴板上屏前的完整性校验（纯逻辑）。
/// 远程桌面 / 跨设备剪贴板同步代理（如 Linux 版向日葵）可能在程序写入剪贴板后
/// 把内容覆盖成旧文本或清空，导致 Ctrl+V 粘不出汉字。仅对含非 ASCII 字符的文本
/// 启用校验，避免给数字 / 英文 / ASCII 符号的常规上屏增加额外开销。
/// </summary>
public static class ClipboardGuard
{
    /// <summary>文本是否包含需要保护的非 ASCII 字符（汉字、全角标点、emoji 等）。</summary>
    public static bool NeedsVerification(string? text)
    {
        if (text is null || text.Length == 0)
        {
            return false;
        }

        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] > 0x7F)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>读回的剪贴板文本是否与期望注入的内容完全一致。</summary>
    public static bool IsIntact(string expected, string? actual)
        => !string.IsNullOrEmpty(expected)
           && string.Equals(expected, actual, StringComparison.Ordinal);
}
