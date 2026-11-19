using System;
using System.Collections.Generic;
using System.Linq;
using Modules.Node.Diagnostics;

namespace Modules.Node.Spec;

/// <summary>诊断处置：是否允许阻断装配/启动。</summary>
public enum NodeDiagnosticDisposition
{
    /// <summary>只可见化，不阻断（规范建议级：声明形态合法但值得收敛）。</summary>
    Advisory,

    /// <summary>阻断（装配不可交付 / 声明自相矛盾）。</summary>
    Blocking,
}

/// <summary>单条诊断的处置分类结果。</summary>
/// <param name="Disposition">处置。</param>
/// <param name="Classified">是否在策略表中有明确登记（<c>false</c> ⇒ 走未分类分支，按阻断处理）。</param>
public readonly record struct NodeDiagnosticClass(NodeDiagnosticDisposition Disposition, bool Classified);

/// <summary>
/// 诊断处置分类结果集（健康裁决的**唯一输入**）。
/// <para>
/// 四面分列的理由：① 未分类必须与阻断可分辨——否则「策略表漏登记一个码」会静默退化成放行；
/// ② 信息面（Info）必须与告警面分开——否则「有 Info」会被误读成「有告警」，把 Degraded 冒充成常态。
/// </para>
/// </summary>
/// <param name="Blocking">阻断项（Error + 处置=Blocking 的 Warning）。</param>
/// <param name="Advisory">已知可放行的告警项（仅 Warning）。</param>
/// <param name="Unclassified">策略表未登记的告警项（fail-closed：同时计入 <paramref name="Blocking"/>）。</param>
/// <param name="Informational">信息项（不参与任何阻断/降级判定，仅可见化）。</param>
public sealed record NodeDiagnosticSummary(
    IReadOnlyList<NodeDiagnostic> Blocking,
    IReadOnlyList<NodeDiagnostic> Advisory,
    IReadOnlyList<NodeDiagnostic> Unclassified,
    IReadOnlyList<NodeDiagnostic> Informational)
{
    /// <summary>阻断级告警计数（不含 Error，Error 由调用方的诊断计数单列）。</summary>
    public int BlockingWarningCount
        => Blocking.Count(static d => d.Severity == NodeDiagnosticSeverity.Warning);

    /// <summary>可放行告警计数（不含未分类）。</summary>
    public int AdvisoryWarningCount
        => Advisory.Count(static d => d.Severity == NodeDiagnosticSeverity.Warning);

    /// <summary>未分类告警计数（阻断级告警的子集）。</summary>
    public int UnclassifiedCount => Unclassified.Count;

    /// <summary>按阻断优先的展示序（Error → 阻断告警 → 已知告警 → 信息），供明细一次性可见。</summary>
    public IEnumerable<NodeDiagnostic> InDisplayOrder()
        => Blocking.Concat(Advisory).Concat(Informational);
}

/// <summary>
/// 诊断处置策略（**事实 / 策略两轴分离的唯一登记点**）。
/// <para>
/// 契约（顺序即语义）：
/// ① <see cref="NodeDiagnosticSeverity.Error"/> 恒阻断（声明自相矛盾即不可装配）；
/// ② <see cref="NodeDiagnosticSeverity.Info"/> 恒不阻断（信息面）；
/// ③ <see cref="NodeDiagnosticSeverity.Warning"/> 按本表的**已知码分类**——已知告警只可见化；
/// ④ Warning 码未登记 ⇒ 按阻断处理并计入未分类（fail-closed：举证责任在要求豁免的一侧）。
/// </para>
/// <para>
/// 为什么不用「WarningsBlock:bool」：布尔把所有告警压成一档，只能全放行或全阻断；而告警的语义
/// 分为「合法设计形态」（如单写者多落点、单键身份无序号）与「真缺陷线索」。分类必须在码一级做，
/// 且只做一次。
/// </para>
/// </summary>
public sealed class NodeDiagnosticPolicy
{
    /// <summary>缺省策略（码表见字段；未知 Warning ⇒ 阻断）。</summary>
    public static readonly NodeDiagnosticPolicy Default = new();

    /// <summary>
    /// 已知可放行告警码（登记依据 = 产生点的语义，而非调用方需要）。
    /// <para>新增码未登记时自动落 fail-closed 分支：先红一次，再决定分类。</para>
    /// </summary>
    private static readonly HashSet<string> AdvisoryCodes = new(StringComparer.Ordinal)
    {
        // 身份/位置形态：单键、轮键、单写者多落点属**合法设计**（校验器产生点注释已声明不阻断）。
        NodeSpecDiagnosticCodes.IdentitySequenceMissing,
        NodeSpecDiagnosticCodes.PlacementTemplateNoOrdinal,
        NodeSpecDiagnosticCodes.WriterShared,
        NodeSpecDiagnosticCodes.CarrierUnbound,
        NodeSpecDiagnosticCodes.PlacementLocalCoordinateUnused,
        // 聚拢声明：可见性提示（不改变读面可达性）。
        NodeSpecDiagnosticCodes.GatherGroupByShadow,
        NodeSpecDiagnosticCodes.GatherShapeNoVisibleField,
    };

    /// <summary>
    /// 已知必须阻断的 Warning 码（当前为空：阻断级问题一律以 Error 表达）。
    /// <para>保留此表是为了让「哪些 Warning 升格为阻断」有单一落点，而不是在裁决处写 if。</para>
    /// </summary>
    private static readonly HashSet<string> BlockingWarningCodes = new(StringComparer.Ordinal);

    /// <summary>分类单条诊断。</summary>
    public NodeDiagnosticClass Classify(NodeDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);

        return diagnostic.Severity switch
        {
            NodeDiagnosticSeverity.Error => new NodeDiagnosticClass(NodeDiagnosticDisposition.Blocking, true),
            NodeDiagnosticSeverity.Info => new NodeDiagnosticClass(NodeDiagnosticDisposition.Advisory, true),
            _ when BlockingWarningCodes.Contains(diagnostic.Code) =>
                new NodeDiagnosticClass(NodeDiagnosticDisposition.Blocking, true),
            _ when AdvisoryCodes.Contains(diagnostic.Code) =>
                new NodeDiagnosticClass(NodeDiagnosticDisposition.Advisory, true),
            // 未登记的 Warning：阻断 + 未分类（fail-closed）。
            _ => new NodeDiagnosticClass(NodeDiagnosticDisposition.Blocking, false),
        };
    }

    /// <summary>按处置分面汇总（阻断 / 已知告警 / 未分类）。</summary>
    public NodeDiagnosticSummary Summarize(IEnumerable<NodeDiagnostic>? diagnostics)
    {
        var blocking = new List<NodeDiagnostic>();
        var advisory = new List<NodeDiagnostic>();
        var unclassified = new List<NodeDiagnostic>();
        var informational = new List<NodeDiagnostic>();

        if (diagnostics is not null)
        {
            foreach (var diagnostic in diagnostics)
            {
                if (diagnostic is null)
                {
                    continue;
                }

                // 信息面单列：Info 不参与任何阻断/降级判定（否则「有 Info」会被读成「有告警」）。
                if (diagnostic.Severity == NodeDiagnosticSeverity.Info)
                {
                    informational.Add(diagnostic);
                    continue;
                }

                var classification = Classify(diagnostic);
                if (classification.Disposition == NodeDiagnosticDisposition.Advisory)
                {
                    advisory.Add(diagnostic);
                    continue;
                }

                blocking.Add(diagnostic);
                if (!classification.Classified)
                {
                    unclassified.Add(diagnostic);
                }
            }
        }

        return new NodeDiagnosticSummary(blocking, advisory, unclassified, informational);
    }
}
