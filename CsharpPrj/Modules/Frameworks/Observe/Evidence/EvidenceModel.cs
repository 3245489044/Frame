using System;

namespace Modules.Observe.Evidence;

/// <summary>观测源类型：决定窗口内每帧写入的聚合方式。</summary>
public enum EvidenceKind
{
    Counter = 0,
    Gauge = 1,
    Distribution = 2,
}

/// <summary>判据读取的统计量；<see cref="Slope"/> 只能配趋势谓词。</summary>
public enum EvidenceStatistic
{
    Last = 0,
    Min = 1,
    Max = 2,
    Mean = 3,
    P50 = 4,
    P95 = 5,
    Slope = 6,
}

/// <summary>五谓词；判定域见 <see cref="EvidenceVerdict"/>。</summary>
public enum EvidencePredicateKind
{
    AtMost = 0,
    AtLeast = 1,
    NonIncreasing = 2,
    NonDecreasing = 3,
    EquivalentTo = 4,
}

/// <summary>
/// 三值判定：<see cref="Undetermined"/> 对应 ⊥，不作放行依据
/// （«axioms:AX-CORE.TruthValueDomainLogic» / «axioms:AX-FRAME.CriterionWellFormedness»）。
/// </summary>
public enum EvidenceVerdict
{
    True = 0,
    False = 1,
    Undetermined = 2,
}

/// <summary>登记期分配的源槽位；采集期只传值，不做字符串查表。</summary>
public readonly record struct EvidenceSourceId(int Value)
{
    public bool IsValid => Value >= 0;
}

/// <summary>
/// 判据只含数值与枚举，不含执行者叙述（«axioms:SEP.JudgmentCarrierStructural»）。
/// <para>不合格判据一律返回 <see cref="EvidenceVerdict.Undetermined"/>，不得当放行依据。</para>
/// </summary>
public readonly record struct EvidenceCriterion(
    EvidencePredicateKind Kind,
    EvidenceStatistic Statistic,
    double Threshold,
    double Tolerance,
    int MinSamples)
{
    /// <summary>可判定性：枚举已定义、数值有限、容差非负、样本下限≥1、趋势只配斜率。</summary>
    public bool IsWellFormed =>
        Enum.IsDefined(Kind)
        && Enum.IsDefined(Statistic)
        && double.IsFinite(Threshold)
        && double.IsFinite(Tolerance)
        && Tolerance >= 0d
        && MinSamples >= 1
        && (!IsTrendPredicate(Kind) || Statistic == EvidenceStatistic.Slope);

    /// <summary>趋势谓词只接受 <see cref="EvidenceStatistic.Slope"/>。</summary>
    public static bool IsTrendPredicate(EvidencePredicateKind kind) =>
        kind is EvidencePredicateKind.NonIncreasing or EvidencePredicateKind.NonDecreasing;
}

/// <summary>
/// 装配期声明：一个源的全部不可变事实。名字与复算命令只用于报告，不进入采集热路径。
/// </summary>
public readonly record struct EvidenceDeclaration(
    string Name,
    EvidenceKind Kind,
    int SubjectCapacity,
    EvidenceCriterion Criterion,
    string Recompute);

/// <summary>
/// 窗口聚合结果：采集器在 <c>Capture</c> 期按环形缓冲算出，供 <see cref="EvidenceJudge"/> 判读。
/// <para><see cref="Min"/>/<see cref="Max"/> 对 Distribution 取自 log2 桶（零/负样本落桶 0，不抬高最小值口径）。</para>
/// </summary>
public readonly record struct EvidenceSample(
    int Frames,
    long Sum,
    long Min,
    long Max,
    double Last,
    double Mean,
    double P50,
    double P95,
    double Slope);

/// <summary>证据复算面：窗口内原始聚合的只读投影，避免只给 verdict 不给依据。</summary>
public readonly record struct EvidenceProof(
    long Sum,
    long Min,
    long Max,
    double Mean,
    double P50,
    double P95,
    double Slope);

/// <summary>报告中的源声明投影；复算命令每条只出现一次。</summary>
public sealed record EvidenceSourceRecord(
    string Source,
    EvidenceKind Kind,
    int SubjectCapacity,
    EvidenceCriterion Criterion,
    string Recompute);

/// <summary>
/// 一条证据：窗口边界 + 判据 + 统计量 + 三值判定 + 复算面。
/// <para><see cref="Suppressed"/> = 自上次发射以来被折叠的同判定窗口数。</para>
/// </summary>
public sealed record EvidenceRecord(
    string Source,
    int Subject,
    long WindowStartFrame,
    long WindowEndFrame,
    int Samples,
    EvidenceStatistic Statistic,
    double Value,
    EvidenceCriterion Criterion,
    EvidenceVerdict Verdict,
    EvidenceProof Proof,
    int Suppressed);

/// <summary>
/// 取证报告：稳定 schema + 帧号 + 窗口长度 + 源声明 + 记录。
/// <para>命名避开 <c>Common.Diagnostics.EvidenceSnapshot</c>（崩溃现场日志环），两者生命周期不同。</para>
/// </summary>
public sealed record EvidenceReport(
    string Schema,
    long Frame,
    int WindowFrames,
    EvidenceSourceRecord[] Sources,
    EvidenceRecord[] Records);
