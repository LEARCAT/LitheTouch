namespace HandwritingIme.Core.Models;

/// <summary>英文候选的大小写形态。</summary>
public enum EnglishCaseMode
{
    /// <summary>全小写。</summary>
    Lower = 0,

    /// <summary>仅首字母大写（句首或临时 Shift）。</summary>
    Capitalized = 1,

    /// <summary>全大写（CapsLock 或用户逐字大写）。</summary>
    Upper = 2,
}

/// <summary>一个英文候选词。Text 为词库中的小写形式，大小写由输入会话决定。</summary>
public sealed record EnglishCandidate(string Text, double Score, int Frequency, int UserCount = 0)
{
    public bool HasText => !string.IsNullOrWhiteSpace(Text);
}

/// <summary>候选来源：正常补全或拼写纠正。</summary>
public enum EnglishCandidateKind
{
    Completion = 0,
    Correction = 1,
}

/// <summary>一次英文前缀查询的结果（未分页）。</summary>
public sealed class EnglishQueryResult
{
    public static EnglishQueryResult Empty(string prefix, string hint)
        => new(prefix, Array.Empty<EnglishCandidate>(), hint, EnglishCandidateKind.Completion);

    public EnglishQueryResult(
        string prefix,
        IReadOnlyList<EnglishCandidate> candidates,
        string hint,
        EnglishCandidateKind kind)
    {
        Prefix = prefix;
        Candidates = candidates;
        Hint = hint;
        Kind = kind;
    }

    public string Prefix { get; }

    public IReadOnlyList<EnglishCandidate> Candidates { get; }

    public string Hint { get; }

    public EnglishCandidateKind Kind { get; }

    public bool HasCandidates => Candidates.Count > 0;

    public bool IsCorrection => Kind == EnglishCandidateKind.Correction;
}

/// <summary>英文输入设置（由 AppSettings 映射，Core 不依赖 WPF）。</summary>
public sealed record EnglishInputOptions(
    bool CompletionEnabled = true,
    int SuggestionCount = 8,
    bool AutoCorrect = true,
    bool SentenceCapitalization = true)
{
    public static EnglishInputOptions Default { get; } = new();

    public EnglishInputOptions Normalized()
        => this with { SuggestionCount = NmCompat.Clamp(SuggestionCount, 1, 20) };
}
