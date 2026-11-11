using System.Collections.Generic;

namespace Share.Observe.Probing;

/// <summary>
/// 运行证据：证明「探针确实在跑」，而不是静默返回空。
/// <para><see cref="Executed"/> 为 false 时，<see cref="ProbeRunResult.Verdict"/> 只可能是
/// <see cref="ProbeVerdict.Disabled"/> / <see cref="ProbeVerdict.NoData"/> / <see cref="ProbeVerdict.Failed"/>，不可能 Passed。</para>
/// </summary>
/// <param name="Serial">进程内单调递增的运行号（同一次运行唯一；0 = 未开始）。</param>
/// <param name="Enabled">探针是否开启。</param>
/// <param name="Attempts">目标解析/尝试次数（开启即 ≥ 1）。</param>
/// <param name="Observations">实际加入的观测条数。</param>
/// <param name="Expected">声明的期望样本数（0 = 未声明覆盖度）。</param>
/// <param name="Covered">期望样本中实际观测到的数量。</param>
/// <param name="ElapsedMs">运行耗时（毫秒）。</param>
public sealed record ProbeEvidence(
    long Serial,
    bool Enabled,
    int Attempts,
    int Observations,
    int Expected,
    int Covered,
    double ElapsedMs)
{
    /// <summary>是否真的执行过（开启且至少尝试过一次）。</summary>
    public bool Executed => Enabled && Attempts > 0;

    /// <summary>覆盖度（0..1）。未声明期望集时为 0：那表示"没有可核对的靶"，不是"全部覆盖"，不得读作满覆盖。</summary>
    public double Coverage => Expected <= 0 ? 0d : Covered / (double)Expected;

    public string Describe()
        => "#" + Serial + " enabled=" + Enabled + " attempts=" + Attempts
           + " observations=" + Observations
           + (Expected <= 0 ? string.Empty : " coverage=" + Covered + "/" + Expected)
           + " elapsedMs=" + ElapsedMs.ToString("0.###");
}

/// <summary>
/// 一次探针运行的完整结果：目标、结论、结构化失败、观测、覆盖度、证据。
/// </summary>
public sealed record ProbeRunResult(
    string ProbeId,
    ProbeTarget Target,
    ProbeVerdict Verdict,
    ProbeFailureReason Failure,
    string? SourceCode,
    string? Detail,
    IReadOnlyList<ProbeObservation> Observations,
    IReadOnlyList<string> Missing,
    ProbeEvidence Evidence)
{
    /// <summary>观测成立（期望样本集全部覆盖且无失败）。</summary>
    public bool IsPassed => Verdict == ProbeVerdict.Passed;

    /// <summary>是否产出了观测（与是否通过无关）。</summary>
    public bool HasData => Observations.Count > 0;

    /// <summary>单行证据：结论 + 失败码 + 运行号 + 观测/覆盖。</summary>
    public string Describe()
        => ProbeId + " [" + Target.Describe() + "] verdict=" + Verdict
           + (Failure == ProbeFailureReason.None ? string.Empty : " failure=" + Failure)
           + (string.IsNullOrEmpty(SourceCode) ? string.Empty : " code=" + SourceCode)
           + (string.IsNullOrEmpty(Detail) ? string.Empty : " detail=" + Detail)
           + (Missing.Count == 0 ? string.Empty : " missing=" + string.Join(",", Missing))
           + " evidence(" + Evidence.Describe() + ")";
}
