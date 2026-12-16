namespace HandwritingIme.Core.Models;

/// <summary>拼音切分出的一个音节。<see cref="IsPartial"/> 表示输入到这里还没打完（前缀匹配）。</summary>
public sealed record SyllableSegment(string Text, bool IsPartial = false);

/// <summary>一条音节切分路径。Score 为对数概率（越大越可信）。</summary>
public sealed class SyllableSegmentation
{
    public SyllableSegmentation(IReadOnlyList<SyllableSegment> segments, double score)
    {
        Segments = segments ?? throw new ArgumentNullException(nameof(segments));
        Score = score;
    }

    public IReadOnlyList<SyllableSegment> Segments { get; }

    public double Score { get; }

    public bool HasPartial => Segments.Count > 0 && Segments[^1].IsPartial;

    public int FullSyllableCount => Segments.Count(segment => !segment.IsPartial);

    /// <summary>用于界面展示的编码，例如 ni'hao。</summary>
    public string Display => string.Join("'", Segments.Select(segment => segment.Text));

    /// <summary>去掉分隔符的纯字母编码。</summary>
    public string Plain => string.Concat(Segments.Select(segment => segment.Text));

    public override string ToString() => $"{Display} ({Score:0.00})";
}

/// <summary>拼音候选。</summary>
public sealed record PinyinCandidate(string Text, double Score, int Frequency, int UserCount = 0)
{
    public bool HasText => !string.IsNullOrWhiteSpace(Text);
}

/// <summary>一次拼音查询的结果（未分页）。</summary>
public sealed class PinyinQueryResult
{
    public static PinyinQueryResult Empty(string input, string hint) => new(input, input, Array.Empty<SyllableSegment>(), Array.Empty<PinyinCandidate>(), hint);

    public PinyinQueryResult(
        string input,
        string codeDisplay,
        IReadOnlyList<SyllableSegment> segments,
        IReadOnlyList<PinyinCandidate> candidates,
        string hint)
    {
        Input = input;
        CodeDisplay = codeDisplay;
        Segments = segments;
        Candidates = candidates;
        Hint = hint;
    }

    public string Input { get; }

    public string CodeDisplay { get; }

    public IReadOnlyList<SyllableSegment> Segments { get; }

    public IReadOnlyList<PinyinCandidate> Candidates { get; }

    public string Hint { get; }

    public bool HasCandidates => Candidates.Count > 0;

    public bool IsEmpty => Input.Length == 0;
}

/// <summary>分页后的拼音候选。</summary>
public sealed record PinyinPage(
    IReadOnlyList<PinyinCandidate> Items,
    int PageIndex,
    int PageCount,
    int Total,
    int PageSize,
    string CodeDisplay,
    string Hint)
{
    public bool HasPrevious => PageIndex > 0;

    public bool HasNext => PageIndex + 1 < PageCount;
}
