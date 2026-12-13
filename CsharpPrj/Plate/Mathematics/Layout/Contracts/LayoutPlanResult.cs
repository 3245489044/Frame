using System.Collections.Generic;

namespace MathematicalAlgorithms.Layout;

/// <summary>布局规划结果：已接受站点、拒绝站点与诊断统计。不可变。</summary>
public sealed record LayoutPlanResult(
    IReadOnlyList<LayoutPlacement> Accepted,
    IReadOnlyList<LayoutPlacement> Rejected,
    LayoutPlanDiagnostics Diagnostics);

/// <summary>布局诊断统计：候选数、接受数、各拒绝原因计数。</summary>
public sealed record LayoutPlanDiagnostics(
    int CandidateCount,
    int AcceptedCount,
    IReadOnlyDictionary<PlacementRejectionReason, int> RejectionCounts)
{
    public int RejectedCount => CandidateCount - AcceptedCount;
}
