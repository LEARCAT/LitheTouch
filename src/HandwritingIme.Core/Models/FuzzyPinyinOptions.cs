namespace HandwritingIme.Core.Models;

/// <summary>
/// 模糊音开关。默认全部关闭；每一项独立生效，拼音查询时同时作用于词库与输入。
/// </summary>
public sealed record FuzzyPinyinOptions
{
    /// <summary>zh / z。</summary>
    public bool ZhZ { get; init; }

    /// <summary>ch / c。</summary>
    public bool ChC { get; init; }

    /// <summary>sh / s。</summary>
    public bool ShS { get; init; }

    /// <summary>n / l。</summary>
    public bool NL { get; init; }

    /// <summary>an / ang（含 ian/iang、uan/uang）。</summary>
    public bool AnAng { get; init; }

    /// <summary>en / eng。</summary>
    public bool EnEng { get; init; }

    /// <summary>in / ing。</summary>
    public bool InIng { get; init; }

    public bool AnyEnabled => ZhZ || ChC || ShS || NL || AnAng || EnEng || InIng;

    public FuzzyPinyinOptions Copy() => this with { };
}
