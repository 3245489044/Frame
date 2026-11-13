using System;

namespace Modules.Observe.Evidence;

/// <summary>
/// 表驱动判据求值：五谓词 × 三值判定，纯函数、零分配，只在窗口边界（<c>Capture</c>）调用。
/// <para>不合格判据一律 ⊥（<see cref="EvidenceVerdict.Undetermined"/>），不作放行依据
/// （«axioms:AX-FRAME.CriterionWellFormedness»）。</para>
/// </summary>
public static class EvidenceJudge
{
    /// <summary>
    /// 求值。<paramref name="statistic"/> 总给出本次判据读取的统计量（即使判定为 ⊥），便于证据复算；
    /// 判据不合格时统计量不可信，固定为 0。
    /// </summary>
    public static EvidenceVerdict Evaluate(
        in EvidenceCriterion criterion,
        in EvidenceSample sample,
        out double statistic)
    {
        statistic = 0d;

        if (!criterion.IsWellFormed)
            return EvidenceVerdict.Undetermined;

        statistic = SelectStatistic(criterion.Statistic, in sample);
        if (!double.IsFinite(statistic))
            return EvidenceVerdict.Undetermined;

        if (sample.Frames < criterion.MinSamples)
            return EvidenceVerdict.Undetermined;

        // 斜率需要至少两个点才有区分力；单点斜率恒 0，不能当趋势成立。
        if (criterion.Statistic == EvidenceStatistic.Slope && sample.Frames < 2)
            return EvidenceVerdict.Undetermined;

        switch (criterion.Kind)
        {
            case EvidencePredicateKind.AtMost:
            {
                double bound = criterion.Threshold + criterion.Tolerance;
                if (!double.IsFinite(bound))
                    return EvidenceVerdict.Undetermined;
                return statistic <= bound ? EvidenceVerdict.True : EvidenceVerdict.False;
            }

            case EvidencePredicateKind.AtLeast:
            {
                double bound = criterion.Threshold - criterion.Tolerance;
                if (!double.IsFinite(bound))
                    return EvidenceVerdict.Undetermined;
                return statistic >= bound ? EvidenceVerdict.True : EvidenceVerdict.False;
            }

            case EvidencePredicateKind.NonIncreasing:
                return statistic <= criterion.Tolerance
                    ? EvidenceVerdict.True
                    : EvidenceVerdict.False;

            case EvidencePredicateKind.NonDecreasing:
                return statistic >= -criterion.Tolerance
                    ? EvidenceVerdict.True
                    : EvidenceVerdict.False;

            case EvidencePredicateKind.EquivalentTo:
                return Math.Abs(statistic - criterion.Threshold) <= criterion.Tolerance
                    ? EvidenceVerdict.True
                    : EvidenceVerdict.False;

            default:
                return EvidenceVerdict.Undetermined;
        }
    }

    private static double SelectStatistic(EvidenceStatistic which, in EvidenceSample sample) => which switch
    {
        EvidenceStatistic.Last => sample.Last,
        EvidenceStatistic.Min => sample.Min,
        EvidenceStatistic.Max => sample.Max,
        EvidenceStatistic.Mean => sample.Mean,
        EvidenceStatistic.P50 => sample.P50,
        EvidenceStatistic.P95 => sample.P95,
        EvidenceStatistic.Slope => sample.Slope,
        _ => double.NaN,
    };
}
