#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 折叠计划器（**唯一折叠实现**）：语义层只产 <see cref="SurfaceRoleIds.Fold"/> 节点，
/// 不出现 details/summary/FoldPanel/字形。
/// <para>
/// 输入 = 合成计划 + 声明策略 + 段级轮次事实；输出 = 折叠后的计划（结构/计数不变）。
/// 载体负责把 Fold 节点投影为自己的折叠控件；未声明折叠 ⇒ 原样返回（零行为变化）。
/// </para>
/// </summary>
public static class FoldPlanner
{
    /// <summary>折叠节点数（递归；供门禁/Headless 断言）。</summary>
    public static int Count(RenderPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return CountNodes(plan.Roots);
    }

    /// <summary>应用折叠：组节点 → Fold，轮段 → 轮折叠（最新轮按策略打开）。</summary>
    /// <param name="plan">合成计划。</param>
    /// <param name="policy">折叠策略（null / None ⇒ 不折叠）。</param>
    /// <param name="round">段轮次（0 = 非轮段）。</param>
    /// <param name="latestRound">本段是否最新轮（策略 OpenLatestRound 用）。</param>
    public static RenderPlan Apply(
        RenderPlan plan,
        FoldPolicy? policy,
        int round = 0,
        bool latestRound = false,
        int collapseAt = 0,
        int bytesAt = 0,
        bool? clusterDefaultOpen = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var foldsRound = policy is not null && policy.Mode != RoundFoldMode.None;
        var thresholds = collapseAt > 0 || bytesAt > 0;
        if (!foldsRound && !thresholds && clusterDefaultOpen is null)
        {
            return plan;
        }

        var roots = Decorate(plan.Roots, collapseAt, bytesAt, clusterDefaultOpen);
        if (foldsRound && round > 0)
        {
            var open = policy!.IsOpen(round, latestRound ? round : round + 1);
            var label = new UiField(
                "round",
                SurfaceCellIds.Badge,
                round.ToString(CultureInfo.InvariantCulture),
                "round");
            roots = new UiSurfaceNode[]
            {
                new(
                    SurfaceRoleIds.Fold,
                    $"fold:round:{round.ToString(CultureInfo.InvariantCulture)}",
                    PresentationWords.Process,
                    "round",
                    new[] { label },
                    roots,
                    open ? UiNodeState.Open : UiNodeState.Closed,
                    new[] { "toggleFold" }),
            };
        }

        // 折叠只改结构，不改诊断（未知字段/失败清单必须原样保留，禁在 Apply 后消失）。
        var collapsed = CountCollapsedRows(roots);
        var counts = plan.Counts is null ? null : plan.Counts with { Collapsed = collapsed };
        return new RenderPlan(plan.ViewKey, roots) { Counts = counts, Diagnostics = plan.Diagnostics };
    }

    private static IReadOnlyList<UiSurfaceNode> Decorate(
        IReadOnlyList<UiSurfaceNode> nodes,
        int collapseAt,
        int bytesAt,
        bool? clusterDefaultOpen)
    {
        if (nodes.Count == 0) return nodes;
        var list = new List<UiSurfaceNode>(nodes.Count);
        foreach (var node in nodes)
        {
            var children = Decorate(node.Children, collapseAt, bytesAt, clusterDefaultOpen);
            if (string.Equals(node.Role, SurfaceRoleIds.Group, StringComparison.Ordinal))
            {
                // 阈值优先：超过 collapseAt/bytesAt 即折叠；未超阈值按 cluster 声明初态。
                var open = OpenOf(node, collapseAt, bytesAt, clusterDefaultOpen);
                list.Add(node with
                {
                    Role = SurfaceRoleIds.Fold,
                    Children = children,
                    State = open ? UiNodeState.Open : UiNodeState.Closed,
                    Actions = node.Actions ?? new[] { "toggleFold" },
                });
                continue;
            }

            list.Add(children == node.Children ? node : node with { Children = children });
        }

        return list;
    }

    /// <summary>组展开判据（阈值 → cluster 初态 → 分类 FoldHint 三级；顺序即语义）。</summary>
    private static bool OpenOf(
        UiSurfaceNode node, int collapseAt, int bytesAt, bool? clusterDefaultOpen)
    {
        if (collapseAt > 0 && node.Children.Count > collapseAt) return false;
        if (bytesAt > 0 && BytesOf(node.Children) > bytesAt) return false;
        if (clusterDefaultOpen is { } declared) return declared;
        return string.Equals(node.FoldHint, "open", StringComparison.Ordinal);
    }

    /// <summary>节点体积（字符数；只用于阈值判定，不参与渲染文本）。</summary>
    private static int BytesOf(IReadOnlyList<UiSurfaceNode> nodes)
    {
        var bytes = 0;
        foreach (var node in nodes)
        {
            foreach (var field in node.Fields)
            {
                if (field.Value is string text) bytes += text.Length;
                else if (field.Value is not null) bytes += field.Value.ToString()?.Length ?? 0;
            }

            bytes += BytesOf(node.Children);
        }

        return bytes;
    }

    /// <summary>折叠行数（关闭的 Fold 节点内默认不可见的行；折叠恒等式的唯一计数来源）。</summary>
    private static int CountCollapsedRows(IReadOnlyList<UiSurfaceNode> nodes)
    {
        var collapsed = 0;
        foreach (var node in nodes)
        {
            var isFold = string.Equals(node.Role, SurfaceRoleIds.Fold, StringComparison.Ordinal);
            if (isFold && node.State == UiNodeState.Closed)
            {
                collapsed += CountRows(node.Children);
                continue;
            }

            collapsed += CountCollapsedRows(node.Children);
        }

        return collapsed;
    }

    private static int CountRows(IReadOnlyList<UiSurfaceNode> nodes)
    {
        var count = 0;
        foreach (var node in nodes)
        {
            if (!string.Equals(node.Role, SurfaceRoleIds.Fold, StringComparison.Ordinal)
                && !string.Equals(node.Role, SurfaceRoleIds.Group, StringComparison.Ordinal))
            {
                count++;
            }

            count += CountRows(node.Children);
        }

        return count;
    }


    private static int CountNodes(IReadOnlyList<UiSurfaceNode> nodes)
    {
        var count = 0;
        foreach (var node in nodes)
        {
            if (string.Equals(node.Role, SurfaceRoleIds.Fold, StringComparison.Ordinal)) count++;
            count += CountNodes(node.Children);
        }

        return count;
    }
}
