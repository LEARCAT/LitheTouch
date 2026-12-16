namespace HandwritingIme.Core.Models;

/// <summary>手写板书写模式。</summary>
public enum WritingMode
{
    /// <summary>单字模式：整块手写板视为一个字，识别结果只输出一个字。</summary>
    SingleCharacter = 0,

    /// <summary>连续模式：按横向间距自动切分字块，逐字识别后拼接。</summary>
    Continuous = 1,
}
