namespace Share.DataSlice.Audit;

/// <summary>三态裁决：通过 / 违反 / 不可判定（不可判定不得降级为通过）。</summary>
public enum SliceVerdictState
{
    Pass = 0,
    Fail = 1,
    Undecidable = 2,
}

/// <summary>裁决结果：状态 + 违规清单（逐条可复算）+ 事实字典。</summary>
public sealed record SliceVerdict(
    SliceVerdictState State,
    IReadOnlyList<string> Violations,
    IReadOnlyDictionary<string, object?> Facts)
{
    public static SliceVerdict Pass(IReadOnlyDictionary<string, object?> facts)
        => new(SliceVerdictState.Pass, Array.Empty<string>(), facts);

    public static SliceVerdict Fail(IReadOnlyList<string> violations, IReadOnlyDictionary<string, object?> facts)
        => new(SliceVerdictState.Fail, violations, facts);

    public static SliceVerdict Undecidable(IReadOnlyList<string> reasons, IReadOnlyDictionary<string, object?> facts)
        => new(SliceVerdictState.Undecidable, reasons, facts);
}
