using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Node.Frame;

/// <summary>
/// 链节点（中性输入）：一个可呈现项的身份 + 排序 + 配对信息。
/// <para>框架零领域词：领域把自身对象投影成本记录后传入；角色由声明映射（<see cref="FrameRoleSpec"/>）解析。</para>
/// </summary>
/// <param name="Key">稳定键（链边端点；同一容器内唯一）。</param>
/// <param name="Kind">类别（角色解析输入）。</param>
/// <param name="Round">所属轮/分组（跨轮时产生 RoundNext 边）。</param>
/// <param name="Order">组内顺序（升序；同序 = 冲突，须可见化）。</param>
/// <param name="CallId">调用配对键（可空；空 = 不参与配对）。</param>
public sealed record FrameChainItem(
    string Key,
    string Kind,
    int Round,
    long Order,
    string? CallId = null);

/// <summary>链边（实例级）：端点键 + 边类别。</summary>
public sealed record FrameChainLink(string FromKey, string ToKey, FrameEdgeType Type);

/// <summary>
/// 链计划结果：节点（输入原序）+ 链边 + 诊断。
/// <para><see cref="EdgeCountConserved"/> = 边数守恒判据（同轮顺序边 + 跨轮边 + 配对边）。</para>
/// </summary>
/// <param name="Items">输入项（原样；调用方按语义排序）。</param>
/// <param name="Links">链边（顺序边在前，配对边在后）。</param>
/// <param name="SeqConflict">同轮同序冲突（载荷非法，须可见化）。</param>
/// <param name="PairCount">调用-结果配对成链点的条数。</param>
/// <param name="ConflictReason">同序冲突原因码（无冲突 = null；受控词 = <see cref="FrameEditReasonIds"/>）。</param>
public sealed record FrameChainPlan(
    IReadOnlyList<FrameChainItem> Items,
    IReadOnlyList<FrameChainLink> Links,
    bool SeqConflict,
    int PairCount,
    string? ConflictReason = null)
{
    /// <summary>按端点取前驱/后继（同轮顺序边优先；无 ⇒ null）。</summary>
    public (string? Prev, string? Next) NeighborsOf(string key)
    {
        string? prev = null;
        string? next = null;
        foreach (var link in Links)
        {
            if (link.Type == FrameEdgeType.Sequence && string.Equals(link.ToKey, key, StringComparison.Ordinal))
                prev = link.FromKey;
            if (link.Type == FrameEdgeType.Sequence && string.Equals(link.FromKey, key, StringComparison.Ordinal))
                next = link.ToKey;
        }

        return (prev, next);
    }
}

/// <summary>
/// 链计划器（**唯一链派生实现**）：顺序边 + 调用-结果配对 + 跨轮串接。
/// <para>
/// 纪律：① 帧不升格为节点（本计划只产边，不产行）；② 配对口径 = 同 <c>CallId</c> 精确配对，
/// 缺 <c>CallId</c> 时按 LIFO 回退（与既有 <see cref="FrameSequencer{T}"/> 同口径）；
/// ③ 同轮同序 ⇒ <see cref="FrameChainPlan.SeqConflict"/>（不静默排序）。
/// </para>
/// </summary>
public static class FrameChainPlanner
{
    /// <summary>构建链计划（输入须按展示序；同轮同序视为冲突）。</summary>
    /// <param name="items">链节点（原序）。</param>
    /// <param name="roles">kind → 角色（兼容重载；转 <see cref="FrameChainSpec"/>）。</param>
    public static FrameChainPlan Build(
        IReadOnlyList<FrameChainItem> items,
        IReadOnlyDictionary<string, FrameRoleSpec>? roles = null)
        => Build(items, roles is null ? FrameChainSpec.Empty : new FrameChainSpec(roles));

    /// <summary>构建链计划（**唯一实现**）：顺序边 + 配对边 + 跨轮串接；口径由 <paramref name="spec"/> 声明。</summary>
    /// <param name="items">链节点（原序）。</param>
    /// <param name="spec">链基座声明（角色/配对/冲突原因）。</param>
    public static FrameChainPlan Build(IReadOnlyList<FrameChainItem> items, FrameChainSpec spec)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(spec);
        var roles = spec.Roles;
        var links = new List<FrameChainLink>();
        if (items.Count == 0) return new FrameChainPlan(items, links, SeqConflict: false, PairCount: 0);

        var conflict = false;
        // 顺序边（同轮相邻） + 跨轮接续边。
        for (var i = 0; i < items.Count - 1; i++)
        {
            var current = items[i];
            var next = items[i + 1];
            if (current.Round != next.Round)
            {
                links.Add(new FrameChainLink(current.Key, next.Key, FrameEdgeType.RoundNext));
                continue;
            }

            if (current.Order == next.Order) conflict = true;
            links.Add(new FrameChainLink(current.Key, next.Key, FrameEdgeType.Sequence));
        }

        // 配对边：口径由 spec 声明（缺省 = 同 CallId 精确配对，缺失回退 LIFO）。
        var pairs = 0;
        if (spec.Pairing != FramePairPolicy.None)
        {
            var allowLifo = spec.Pairing == FramePairPolicy.CallIdThenLifo;
            var openByCallId = new Dictionary<string, int>(StringComparer.Ordinal);
            var openLifo = new Stack<int>();
            for (var index = 0; index < items.Count; index++)
            {
                var role = RoleOf(items[index].Kind, roles);
                if (role == FrameRoleIds.Call)
                {
                    if (!string.IsNullOrWhiteSpace(items[index].CallId))
                        openByCallId[items[index].CallId!] = index;
                    else if (allowLifo)
                        openLifo.Push(index);
                    continue;
                }

                if (role != FrameRoleIds.Result) continue;

                var matched = -1;
                if (!string.IsNullOrWhiteSpace(items[index].CallId)
                    && openByCallId.Remove(items[index].CallId!, out var byId))
                {
                    matched = byId;
                }
                else if (allowLifo && openLifo.Count > 0)
                {
                    matched = openLifo.Pop();
                }

                if (matched >= 0)
                {
                    links.Add(new FrameChainLink(items[matched].Key, items[index].Key, FrameEdgeType.CallResult));
                    pairs++;
                }
            }
        }

        return new FrameChainPlan(
            items,
            links,
            conflict,
            pairs,
            ConflictReason: conflict ? spec.SeqConflictReason : null);
    }

    /// <summary>kind → 角色（未登记 ⇒ plain，可见不丢）。</summary>
    public static string RoleOf(string? kind, IReadOnlyDictionary<string, FrameRoleSpec>? roles)
        => kind is not null && roles is not null && roles.TryGetValue(kind, out var spec)
            ? spec.RoleId
            : FrameRoleIds.Plain;
}
