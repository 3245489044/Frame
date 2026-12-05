#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using UiBackend.Abstractions;

namespace UiBackend.Html;

/// <summary>预算裁决结果：<paramref name="Kept"/> 必落地；<paramref name="Dropped"/> 本拍丢弃。</summary>
public readonly record struct BudgetDecision(
    IReadOnlyList<SectionPlan> Kept,
    IReadOnlyList<SectionPlan> Dropped,
    int Nodes,
    int Bytes,
    string? DegradeReason);

/// <summary>帧级预算裁决结果（目标粒度）：仅回答「哪些目标本拍不写」，内容取舍由节策略负责。</summary>
public readonly record struct TargetBudgetDecision(
    IReadOnlyList<UiWriteTarget> Kept,
    int Dropped,
    bool OverCapAfterKeep,
    string? DegradeReason);

/// <summary>
/// 每拍预算（以**节点数**为主预算，对齐设计 D4）：超限 ⇒ 先丢装饰（progressive）→ 再丢 volatile →
/// **stable（壳/结构/内容）永不丢弃**（丢整节 = 缺块/陈旧 DOM，比慢更差）；节点仍超只记账
/// （reason=oversize-single-section）。交互拍永不丢弃（只可见化降级原因）。每次降级必带 reason（禁静默）。
/// <para>**字节超限不整节丢弃**：字节只是辅助预算；字节超限只记账（reason=bytes-over-budget）并整节落地。</para>
/// <para>受害者选择单源：只有 <see cref="SurfaceStage.Decorations"/> 与 <see cref="SectionVariance.Volatile"/>
/// 可丢；禁按体量裁 stable（主内容区通常最大，按体量裁会系统性删掉主内容）。</para>
/// </summary>
public static class WriteBudgetPolicy
{
    /// <summary>
    /// 帧级预算（**时间/ops 上限**）：跳叶子 → 跳流段 → 多目标按体量裁剪 → 单目标超限仍落地（留陈旧 DOM 比慢更差）。
    /// <para>与 <see cref="Decide"/> 分工：本方法只回答「本拍写哪些目标」，不决定节内容取舍（单源 = 本节策略文件）。</para>
    /// </summary>
    public static TargetBudgetDecision DecideTargets(
        UiWritePlan plan,
        int maxOps,
        int maxBytes,
        Func<IReadOnlyList<UiWriteTarget>, int> estimateBytes,
        Func<UiWriteTarget, int> estimateTargetBytes)
    {
        var targets = plan.Targets;
        var ops = targets.Count;
        var bytes = estimateBytes(targets);
        if (ops <= maxOps && bytes <= maxBytes)
            return new TargetBudgetDecision(targets, 0, false, null);

        var kept = new List<UiWriteTarget>(targets.Count);
        var droppedLeaves = 0;
        var droppedStreams = 0;
        var leafPayload = plan.Kind is UiWriteKind.Leaf or UiWriteKind.Composite or UiWriteKind.TreeAndLeaf;
        foreach (var target in targets)
        {
            if (leafPayload && target.Payload is string) { droppedLeaves++; continue; }
            if (target.Payload is UiStreamAppend or UiStreamTrim) { droppedStreams++; continue; }
            kept.Add(target);
        }

        var reason = droppedLeaves > 0 ? "leaf-skipped" : droppedStreams > 0 ? "stream-skipped" : "over-budget";

        // 帧级同样不按体量裁整目标：整目标丢弃 = 主内容区缺块 / 陈旧 DOM，比慢更差。
        // 目标数仍越界只记账（reason=oversize-target-kept），由 metrics 可见化；禁静默删主区。
        if (kept.Count > maxOps)
            reason = "oversize-target-kept";

        var dropped = ops - kept.Count;
        var overAfterKeep = kept.Count > maxOps || estimateBytes(kept) > maxBytes;
        return new TargetBudgetDecision(kept, dropped, overAfterKeep, reason);
    }

    public static BudgetDecision Decide(
        WriteBudget budget, IReadOnlyList<SectionPlan> sections, UiWriteSource source, bool progressive = true)
    {
        if (sections is null || sections.Count == 0)
            return new BudgetDecision(Array.Empty<SectionPlan>(), Array.Empty<SectionPlan>(), 0, 0, null);

        // 一次遍历：总量（后续只操作累加变量，禁重扫/重算 sections）。
        var nodes = 0;
        var bytes = 0;
        foreach (var section in sections)
        {
            nodes += Math.Max(0, section.Nodes);
            bytes += Math.Max(0, section.Bytes);
        }

        var overNodes = budget.MaxNodes > 0 && nodes > budget.MaxNodes;
        var overBytes = budget.MaxBytes > 0 && bytes > budget.MaxBytes;
        if (!overNodes && !overBytes)
            return new BudgetDecision(sections, Array.Empty<SectionPlan>(), nodes, bytes, null);

        // 交互永不丢弃：写丢交互比慢更差（判据可复算：degradeReason 记 interactive-over-budget）。
        if (source == UiWriteSource.Interactive)
            return new BudgetDecision(sections, Array.Empty<SectionPlan>(), nodes, bytes, "interactive-over-budget");

        // F5 渐进表面：预算压力下先丢「装饰」阶段（徽标/成本/易变叶子），壳/结构/内容保留。
        var kept = new List<SectionPlan>(sections.Count);
        var dropped = new List<SectionPlan>();
        var keptNodes = 0;
        var keptBytes = 0;
        foreach (var section in sections)
        {
            if (progressive && section.Stage == SurfaceStage.Decorations)
            {
                dropped.Add(section);
                continue;
            }

            kept.Add(section);
            keptNodes += Math.Max(0, section.Nodes);
            keptBytes += Math.Max(0, section.Bytes);
        }

        var reason = overNodes ? "nodes-over-budget" : "bytes-over-budget";
        if (dropped.Count > 0) reason = "decorations-over-budget";

        overNodes = budget.MaxNodes > 0 && keptNodes > budget.MaxNodes;
        overBytes = budget.MaxBytes > 0 && keptBytes > budget.MaxBytes;
        if (!overNodes && !overBytes)
            return new BudgetDecision(kept, dropped, keptNodes, keptBytes, reason);

        // 1) 再丢 volatile（tick/stream）；一次遍历构建 stable 并累加。
        var stable = new List<SectionPlan>(kept.Count);
        var stableNodes = 0;
        var stableBytes = 0;
        foreach (var section in kept)
        {
            if (section.Variance == SectionVariance.Volatile)
            {
                dropped.Add(section);
                continue;
            }

            stable.Add(section);
            stableNodes += Math.Max(0, section.Nodes);
            stableBytes += Math.Max(0, section.Bytes);
        }

        kept = stable;
        keptNodes = stableNodes;
        keptBytes = stableBytes;
        if (dropped.Count > 0) reason = "decorations-over-budget";

        overNodes = budget.MaxNodes > 0 && keptNodes > budget.MaxNodes;
        overBytes = budget.MaxBytes > 0 && keptBytes > budget.MaxBytes;
        if (!overNodes && !overBytes)
            return new BudgetDecision(kept, dropped, keptNodes, keptBytes, reason);

        // 2) stable（壳/结构/内容）永不丢弃：按体量裁 stable 会系统性删掉最大的主内容区，
        //    导致「主区缺块 + 整次刷新被判失败」。超限只记账，整节落地（留陈旧 DOM 比丢块更差）。
        reason = overNodes ? "oversize-single-section" : "bytes-over-budget-kept";
        return new BudgetDecision(kept, dropped, keptNodes, keptBytes, reason);
    }
}
