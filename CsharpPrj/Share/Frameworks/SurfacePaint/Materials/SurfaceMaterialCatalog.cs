#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using Modules.Frameworks.SurfaceEffectivePlan;
using Share.Conversation.Rendering.Surface;

namespace Share.SurfacePaint.Materials;

/// <summary>
/// 材质目录（进程级·单一写入点）：容器键 → 槽 → 已解析材质。
/// <para>整份 <see cref="SurfaceMaterialPublication"/> 一次原子替换；所有查询从同一个当前快照读取，
/// 不把 draw/property/family/page 等字段拼成不同代组合。</para>
/// </summary>
public static class SurfaceMaterialCatalog
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>> EmptyCatalog =
        new Dictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>>(StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, ResolvedMaterial> EmptySlots =
        new Dictionary<string, ResolvedMaterial>(StringComparer.Ordinal);

    private static readonly AtomicSnapshot<SurfaceMaterialPublication> State = new(SurfaceMaterialPublication.Empty);

    /// <summary>完整目录信封（值 + 代次）的一次原子读取。</summary>
    public static SurfaceSnapshot<SurfaceMaterialPublication> CurrentSnapshot => State.Current!;

    /// <summary>目录代次：一次完整发布只 +1，与 <see cref="Current"/> 来自同一原子信封。</summary>
    public static long Revision => CurrentSnapshot.Revision;

    /// <summary>一次发布整份目录；发布前调用方必须完成所有面的构造。</summary>
    public static void Publish(SurfaceMaterialPublication publication)
    {
        ArgumentNullException.ThrowIfNull(publication);

        var normalized = new SurfaceMaterialPublication(
            publication.Containers ?? EmptyCatalog,
            publication.PropertyContainers ?? EmptyCatalog,
            publication.FamilyDraw ?? EmptySlots,
            publication.FamilyProperty ?? EmptySlots,
            publication.Global,
            publication.GlobalProperty,
            publication.PageBackground,
            publication.PropertyFrost);

        State.Publish(normalized);
    }

    /// <summary>当前发布的完整快照（只读）。</summary>
    public static SurfaceMaterialPublication Current => CurrentSnapshot.Value;

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>> Containers
        => Current.Containers ?? EmptyCatalog;

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>> PropertyContainers
        => Current.PropertyContainers ?? EmptyCatalog;

    private static IReadOnlyDictionary<string, ResolvedMaterial> FamilyDrawSlots
        => Current.FamilyDraw ?? EmptySlots;

    private static IReadOnlyDictionary<string, ResolvedMaterial> FamilyPropertySlots
        => Current.FamilyProperty ?? EmptySlots;

    /// <summary>按材质槽取族级属性通道材质（未命中 ⇒ null）。</summary>
    public static ResolvedMaterial? FamilyProperty(string? slot)
        => slot is { Length: > 0 } && FamilyPropertySlots.TryGetValue(slot, out var material) ? material : null;

    /// <summary>按材质槽取族级绘制通道材质（未命中 ⇒ null）。</summary>
    public static ResolvedMaterial? FamilyDraw(string? slot)
        => slot is { Length: > 0 } && FamilyDrawSlots.TryGetValue(slot, out var material) ? material : null;

    /// <summary>清空目录（清空 = 发布一份空快照；代次 +1）。</summary>
    public static void Clear() => Publish(SurfaceMaterialPublication.Empty);

    /// <summary>页面底色（未上色背后的唯一兜底；null ⇒ 保持系统色）。</summary>
    public static Color? PageBackground => Current.PageBackground;

    /// <summary>属性通道磨砂开关（声明 <c>property_frost</c> 的唯一发布面）。</summary>
    public static bool PropertyFrost => Current.PropertyFrost;

    /// <summary>全局回退材质（绘制通道；null ⇒ 无回退，保持纯属性着色）。</summary>
    public static ResolvedMaterial? Global => Current.Global;

    /// <summary>全局回退材质（属性通道；已按通道能力降级）。</summary>
    public static ResolvedMaterial? GlobalProperty => Current.GlobalProperty;

    /// <summary>按容器键取材质（绘制通道；未命中 ⇒ null）。</summary>
    public static IReadOnlyDictionary<string, ResolvedMaterial>? For(string? key)
    {
        if (key is not { Length: > 0 }) return null;

        var containers = Containers;
        if (containers.TryGetValue(key, out var exact)) return exact;

        // 只在唯一后缀命中时桥接；多视图同后缀 ⇒ null，禁止跨视图串材质。
        IReadOnlyDictionary<string, ResolvedMaterial>? unique = null;
        var suffix = ":" + key;
        foreach (var pair in containers)
        {
            if (!pair.Key.EndsWith(suffix, StringComparison.Ordinal)) continue;
            if (unique is not null) return null;
            unique = pair.Value;
        }

        return unique;
    }

    /// <summary>按容器键取材质（属性通道；未命中 ⇒ null）。</summary>
    public static IReadOnlyDictionary<string, ResolvedMaterial>? ForProperty(string? key)
        => key is { Length: > 0 } && PropertyContainers.TryGetValue(key, out var materials) ? materials : null;

    /// <summary>当前绘制通道目录快照（只读；诊断/断言用）。</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>> Snapshot => Containers;

    /// <summary>当前属性通道目录快照（只读；诊断/断言用）。</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>> SnapshotProperty => PropertyContainers;

    /// <summary>目录条目数（诊断/测试判据）。</summary>
    public static int Count => Containers.Count;

    /// <summary>进程内是否已发布任何可绘制/可属性化表面（启用判据单源）。</summary>
    public static bool HasPublishedSurfaces => Current.HasPublishedSurfaces;
}
