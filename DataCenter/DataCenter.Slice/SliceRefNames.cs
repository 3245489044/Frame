namespace DataCenter.Slice;

/// <summary>
/// 切片点命名单源（时间切片 ↔ 运行边界的固定映射）。ref 只增不改；同名重复 = 红。
/// </summary>
public static class SliceRefNames
{
    public const string RunScope = "run";
    public const string RoundScope = "round";
    public const string IterationScope = "iter";
    public const string CandidateScope = "cand";

    public static string RunStart(string runId) => $"run:{runId}:start";

    public static string RunEnd(string runId) => $"run:{runId}:end";

    public static string RoundStart(string runId, int round) => $"round:{runId}#R{round}:start";

    public static string RoundEnd(string runId, int round) => $"round:{runId}#R{round}:end";

    public static string IterationStart(string iterationId) => $"iter:{iterationId}:start";

    public static string IterationSettle(string iterationId) => $"iter:{iterationId}:settle";

    public static string CandidateBase(string candidateId) => $"cand:{candidateId}:base";

    public static string CandidateResult(string candidateId) => $"cand:{candidateId}:result";
}
