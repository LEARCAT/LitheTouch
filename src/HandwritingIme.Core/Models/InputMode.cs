namespace HandwritingIme.Core.Models;

/// <summary>
/// 输入模式。前四种为运行时模式，共用同一条候选条与上屏管线（TextCommitService）；
/// Numbers 仅作为「默认键盘」的启动选项，启动时映射到拼音模式 + 数字键盘面。
/// </summary>
public enum InputMode
{
    /// <summary>手写：Windows Ink / ONNX 识别。</summary>
    Handwriting = 0,

    /// <summary>拼音：全拼 + 简拼 + 前缀匹配。</summary>
    Pinyin = 1,

    /// <summary>笔画：五笔画（横竖撇点折）+ 通配键。</summary>
    Stroke = 2,

    /// <summary>英文：单词补全、拼写纠正、大小写状态机，符号面板沿用。</summary>
    EnglishSymbol = 3,

    /// <summary>数字：默认键盘选项；启动时展开数字键盘，等价于点顶栏「数字」页签。</summary>
    Numbers = 4,
}
