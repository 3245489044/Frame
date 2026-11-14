#nullable enable

using System;
using System.Collections.Generic;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>一个待判定的面：视图 + 槽 + 声明解析出的材质（构建点的输入单元）。</summary>
/// <param name="View">表面视图键（空串 = 计划级槽表，不隶属任何视图）。</param>
/// <param name="Slot">材质槽。</param>
/// <param name="Material">声明解析出的材质。</param>
public readonly record struct SurfaceSlotSource(string View, string Slot, ResolvedMaterial Material);

/// <summary>
/// 逐面结论表（**唯一构建点 / 唯一按槽读取面**）。
/// <para>纪律：<see cref="Build"/> 是纯函数（同一输入两次构建逐字段相等，无静态可变缓存）；
/// 表只答「这个 (视图, 槽) 画成什么」，不答「这个宿主最高能画到哪一档」（窗口级事实仍归选层入口）。</para>
/// <para>同一槽被多个视图映射到不同材质 ⇒ 保留首个并记 <c>slot-ambiguous:&lt;v1&gt;/&lt;v2&gt;</c>，
/// 禁静默取第一个当唯一真值（旧 <c>FindMaterial</c> 的静默首命中即由此收敛）。</para>
/// </summary>
public sealed class SurfaceFaceResolutionTable
{
    /// <summary>空表（未装配；消费方必须显式降级）。</summary>
    public static readonly SurfaceFaceResolutionTable Empty = new(
        new Dictionary<string, SurfaceFaceResolution>(StringComparer.Ordinal),
        new Dictionary<string, string>(StringComparer.Ordinal));

    private readonly Dictionary<string, SurfaceFaceResolution> _bySlot;
    private readonly Dictionary<string, string> _ambiguities;

    private SurfaceFaceResolutionTable(
        Dictionary<string, SurfaceFaceResolution> bySlot,
        Dictionary<string, string> ambiguities)
    {
        _bySlot = bySlot;
        _ambiguities = ambiguities;
    }

    /// <summary>全部逐面结论（槽 → 结论；只读视图）。</summary>
    public IReadOnlyDictionary<string, SurfaceFaceResolution> All => _bySlot;

    /// <summary>是否未构建出任何结论。</summary>
    public bool IsEmpty => _bySlot.Count == 0;

    /// <summary>按槽读取（**唯一读取面**）；未覆盖 ⇒ null（不伪造结论）。</summary>
    /// <param name="slot">材质槽。</param>
    public SurfaceFaceResolution? Of(string? slot)
        => slot is { Length: > 0 } key && _bySlot.TryGetValue(key, out var value) ? value : null;

    /// <summary>该槽的多视图歧义码（无歧义 ⇒ null）。</summary>
    /// <param name="slot">材质槽。</param>
    public string? AmbiguityOf(string? slot)
        => slot is { Length: > 0 } key && _ambiguities.TryGetValue(key, out var value) ? value : null;

    /// <summary>
    /// 构建逐面结论（唯一构建点）：槽枚举 → 宿主事实三键 → 解释器 → 结论。
    /// </summary>
    /// <param name="slots">槽来源（顺序 = 解析优先级：视图容器优先，计划级槽表随后）。</param>
    /// <param name="table">材质表（声明派生）。</param>
    /// <param name="carrier">载体 id。</param>
    /// <param name="channel">通道 id（draw / property / css）。</param>
    /// <param name="facts">宿主事实（null ⇒ 按视图读 <see cref="SurfaceHostFacts.CurrentFor"/>）。</param>
    public static SurfaceFaceResolutionTable Build(
        IEnumerable<SurfaceSlotSource> slots,
        SurfaceMaterialTable table,
        string carrier,
        string channel,
        SurfaceHostFactsSnapshot? facts = null)
    {
        ArgumentNullException.ThrowIfNull(slots);
        ArgumentNullException.ThrowIfNull(table);

        var bySlot = new Dictionary<string, SurfaceFaceResolution>(StringComparer.Ordinal);
        var ambiguities = new Dictionary<string, string>(StringComparer.Ordinal);
        var carrierFacts = new SurfaceCarrierFacts(carrier ?? string.Empty, string.IsNullOrWhiteSpace(channel) ? "draw" : channel);
        foreach (var entry in slots)
        {
            if (string.IsNullOrEmpty(entry.Slot)) continue;
            // 材质 id 为空也必须入表：落笔用的是 ResolvedMaterial（`Source`），不是查表键。
            // 旧 FindMaterial 同样会返回这类材质；按 id 过滤会让整卡「无人画」⇒ 纯黑。
            var viewFacts = facts ?? SurfaceHostFacts.CurrentFor(carrier, entry.View);
            var ids = SurfaceTierReach.IdsOf(viewFacts);
            var plan = SurfaceMaterialInterpreter.Resolve(
                table,
                new SurfaceFaceFacts(entry.Slot, entry.Material.MaterialId, ids.Declared, ids.Reachable, ids.Budget),
                carrierFacts,
                ids.Budget is null ? null : new SurfaceMaterialBudget(ids.Budget));
            if (bySlot.TryGetValue(entry.Slot, out var existing))
            {
                if (!string.Equals(existing.Source.MaterialId, entry.Material.MaterialId, StringComparison.Ordinal))
                {
                    ambiguities[entry.Slot] = "slot-ambiguous:" + existing.View + "/" + entry.View;
                }

                continue;
            }

            bySlot[entry.Slot] = new SurfaceFaceResolution(
                entry.View ?? string.Empty, entry.Slot, entry.Material, plan, plan.Reason);
        }

        return bySlot.Count == 0 && ambiguities.Count == 0
            ? Empty
            : new SurfaceFaceResolutionTable(bySlot, ambiguities);
    }
}
