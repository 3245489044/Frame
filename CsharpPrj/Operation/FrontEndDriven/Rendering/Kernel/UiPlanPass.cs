#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace FrontEndDriven.Kernel;

/// <summary>
/// 唯一计划点（纯函数）：无 IO、无日志、无定时器、无控件写。
/// <para>输入 = 当前快照 + 上一帧快照；输出 = 四 section 的差异计划。同一输入必得同一计划（可复算）。</para>
/// </summary>
internal static class UiPlanPass
{
    internal static FramePlan Plan(UiWorld world, UiWorld? previous, IUiGeometrySource? geometry = null)
    {
        var prev = previous is null
            ? null
            : previous.Nodes.ToDictionary(n => n.ControlId, n => n, StringComparer.Ordinal);

        var layout = new List<LayoutEntry>();
        var material = new List<MaterialEntry>();
        var degraded = new List<MaterialDegradation>();
        var surface = new List<SurfaceEntry>();
        var html = new List<HtmlEntry>();

        foreach (var node in world.Nodes)
        {
            if (!node.Visible)
                continue;

            UiNode? before = null;
            if (prev is not null)
                prev.TryGetValue(node.ControlId, out before);

            // 目标几何：来源注入优先；无来源则退化为"当前几何"（纯快照差异）。
            var target = node.Bounds;
            if (geometry is not null && geometry.TryGetTarget(node, out var injected))
                target = injected;

            if (before is null || before.Bounds != target)
                layout.Add(new LayoutEntry(node.ControlId, target));

            if (!string.IsNullOrEmpty(node.MaterialRef)
                && (before is null || !string.Equals(before.MaterialRef, node.MaterialRef, StringComparison.Ordinal)))
                material.Add(new MaterialEntry(node.ControlId, node.MaterialRef!));

            // 降级事实：每次遍历都产出终态（不是差异），因为「仍在降级」本身是必需可见的事实。
            if (node.DegradedReason is { Length: > 0 } reason)
                degraded.Add(new MaterialDegradation(
                    node.ControlId, node.Kind, node.MaterialRef, null, reason));

            if (!string.IsNullOrEmpty(node.SurfaceSlot)
                && (before is null || !string.Equals(before.SurfaceSlot, node.SurfaceSlot, StringComparison.Ordinal)))
                surface.Add(new SurfaceEntry(node.ControlId, node.SurfaceSlot!));

            if (!string.IsNullOrEmpty(node.TextKey)
                && (before is null || !string.Equals(before.TextKey, node.TextKey, StringComparison.Ordinal)))
                html.Add(new HtmlEntry(node.ControlId, node.TextKey!));
        }

        var changed = layout.Count > 0 || material.Count > 0 || surface.Count > 0 || html.Count > 0;
        return new FramePlan(
            Revision: world.TreeRevision,
            Changed: changed,
            Layout: new LayoutSection(world.TreeRevision, layout),
            Material: new MaterialSection(world.TreeRevision, material, degraded),
            Surface: new SurfaceSection(world.TreeRevision, surface),
            Html: new HtmlSection(world.TreeRevision, html));
    }

    /// <summary>事实账：只读快照/计划/事务外观测的派生量，不含任何独立计数器。</summary>
    internal static FrameFacts Facts(
        UiWorld world,
        FramePlan plan,
        IReadOnlyDictionary<string, double>? durations = null,
        FrameObservations? observed = null)
    {
        var degraded = world.Nodes.Where(n => n.State == UiNodeState.Degraded).ToList();

        // 按受控原因码分组（不是按状态枚举）：同一「降级」状态下的不同原因必须可分辨。
        var byReason = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var group in degraded.GroupBy(n => n.DegradedReason ?? "unknown", StringComparer.Ordinal))
            byReason[group.Key] = group.Count();

        // 光样降级不是逐控件事实（进程级原因码）：并入同一张账，避免第二出口。
        if (observed is { } light)
        {
            foreach (var pair in light.LightDegradedByReason)
            {
                byReason.TryGetValue(pair.Key, out var existing);
                byReason[pair.Key] = existing + pair.Value;
            }
        }

        var samples = string.Join(
            ",", degraded.Take(3).Select(n => n.Kind));

        return new FrameFacts(
            Controls: world.Nodes.Count,
            Cards: world.Nodes.Count(n => !string.IsNullOrEmpty(n.SurfaceSlot)),
            Projected: world.Nodes.Count(n => n.Visible),
            Materialized: world.Nodes.Count(n => !string.IsNullOrEmpty(n.MaterialRef)),
            Changed: plan.Layout.Changed.Count + plan.Material.Changed.Count + plan.Surface.Changed.Count + plan.Html.Changed.Count,
            Degraded: degraded.Count,
            DegradedSamples: samples.Length == 0 ? "-" : samples,
            DegradedByReason: byReason,
            DurationsMs: durations ?? new Dictionary<string, double>(StringComparer.Ordinal),
            Observed: observed ?? FrameObservations.Empty);
    }
}
