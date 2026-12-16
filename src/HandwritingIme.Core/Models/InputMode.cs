namespace HandwritingIme.Core.Models;

/// <summary>输入模式。四种模式共用同一条候选条与上屏管线（TextCommitService）。</summary>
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
}
