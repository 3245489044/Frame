using System.Collections.Generic;
using System.Linq;

namespace Operation.ReconcileDriven.Reference;

/// <summary>四分类处置（与 <c>-Mode scan</c> 清单一一对应）。</summary>
public enum ReferenceDisposition
{
    /// <summary>可解析且摘要一致。</summary>
    Valid = 0,

    /// <summary>可自动收敛（C1/C2/C3；C3 需显式开关）。</summary>
    AutoUpdatable = 1,

    /// <summary>转人工（C4/C5/C5'）。</summary>
    NeedManual = 2,

    /// <summary>无法判定（悬空/非法身份按本类；必须可见红项）。</summary>
    Unresolved = 3,
}

/// <summary>
/// 单条裁决（<b>X 输出</b>）：判据码 + 处置分类 + 变更数据 + 结构理由。
/// <para>每条的 <see cref="Detail"/> 必须可复算（缺失路径 / 前后摘要 / 命中数），禁执行者叙述。</para>
/// </summary>
public sealed record ReferenceDriftFinding(
    string Code,
    ReferenceDisposition Disposition,
    ReferenceId? Id,
    ReferenceChangeKind? Change,
    string? Before,
    string? After,
    string? RequiresFlag,
    IReadOnlyList<string> FailedGates,
    string Detail)
{
    /// <summary>是否有判据码（Valid 条目无码）。</summary>
    public bool HasCode => !string.IsNullOrEmpty(Code);

    /// <summary>渲染用身份文本（无身份时 = &lt;none&gt;）。</summary>
    public string RefId => Id?.ToString() ?? "<none>";
}

/// <summary>
/// 对账裁决（RD1–RD5 计数 + 四分类 + 判红总位）：门禁与诊断共用同一结构，
/// 禁「报告与执行各算一遍」。
/// </summary>
public sealed class ReferenceDriftVerdict
{
    /// <summary>构造裁决（计数表按码表补零，保证输出行稳定）。</summary>
    public ReferenceDriftVerdict(
        IReadOnlyList<ReferenceDriftFinding> findings,
        IReadOnlyDictionary<string, int> counts,
        bool hasRed)
    {
        Findings = findings;
        Counts = counts;
        HasRed = hasRed;
    }

    /// <summary>逐条裁决。</summary>
    public IReadOnlyList<ReferenceDriftFinding> Findings { get; }

    /// <summary>判据码计数（RD1–RD5 恒有键，缺项为 0）。</summary>
    public IReadOnlyDictionary<string, int> Counts { get; }

    /// <summary>是否出现判红项（按码表默认档 + 载体分档）。</summary>
    public bool HasRed { get; }

    /// <summary>按处置分类过滤。</summary>
    public IReadOnlyList<ReferenceDriftFinding> Of(ReferenceDisposition disposition)
        => Findings.Where(f => f.Disposition == disposition).ToArray();
}
