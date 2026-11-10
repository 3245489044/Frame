#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Share.SurfacePaint.Compat;

/// <summary>
/// 材质缺口分类（**唯一受控词表**）：一次解析的结局，日志、断言与计数共读同一枚举。
/// <para>为什么必须单源：旧实现把「目录还没装载」「键域根本对不上」「属性通道本就不需要」三种
/// 互斥成因压成同一个 <c>container-absent</c>，于是同一事实在日志里是 WARNING、在判据里是 <c>Pending(⊥)</c>，
/// 任何"多少条未解析"的统计都无法复算。</para>
/// </summary>
public enum SurfaceGapKind
{
    /// <summary>声明面命中（<c>descriptor.SkinRefs</c>）。</summary>
    ResolvedDeclared = 0,

    /// <summary>族声明槽命中（与键空间无关，结构宿主的正路）。</summary>
    ResolvedFamilySlot = 1,

    /// <summary>容器目录按键命中。</summary>
    ResolvedCatalog = 2,

    /// <summary>属性通道控件：不需要绘制材质（不是缺口）。</summary>
    NotApplicableProperty = 3,

    /// <summary>目录尚未装载（装饰早于装配）。</summary>
    CatalogNotReady = 4,

    /// <summary>目录已装载，但键空间与控件名不相交（命名域错位）。</summary>
    KeyNamespaceMismatch = 5,

    /// <summary>容器命中但无背景槽。</summary>
    NoBackgroundSlot = 6,
}

/// <summary>材质缺口分类器（纯函数；判据载体 = 计数与键命中结果等结构事实）。</summary>
public static class SurfaceMaterialGap
{
    /// <summary>分类：按「声明 → 族槽 → 目录 → 通道」的固定段序求值，首命中即返回。</summary>
    /// <param name="declaredHit">声明面是否命中。</param>
    /// <param name="familySlotHit">族槽是否命中。</param>
    /// <param name="catalogContainerHit">容器键是否命中。</param>
    /// <param name="catalogHasBackgroundSlot">容器命中后是否取到背景槽（命中但无槽 ⇒ false）。</param>
    /// <param name="catalogCount">当前绘制目录条目数（区分「未装载」与「键不匹配」）。</param>
    /// <param name="propertyChannel">是否属性通道（属性通道不需要绘制材质）。</param>
    public static SurfaceGapKind Classify(
        bool declaredHit,
        bool familySlotHit,
        bool catalogContainerHit,
        bool catalogHasBackgroundSlot,
        int catalogCount,
        bool propertyChannel)
    {
        if (declaredHit) return SurfaceGapKind.ResolvedDeclared;
        if (familySlotHit) return SurfaceGapKind.ResolvedFamilySlot;
        if (catalogContainerHit)
        {
            return catalogHasBackgroundSlot ? SurfaceGapKind.ResolvedCatalog : SurfaceGapKind.NoBackgroundSlot;
        }

        if (propertyChannel) return SurfaceGapKind.NotApplicableProperty;
        return catalogCount == 0 ? SurfaceGapKind.CatalogNotReady : SurfaceGapKind.KeyNamespaceMismatch;
    }

    /// <summary>受控码（日志 <c>gap=</c> 字段与断言读同一拼写）。</summary>
    /// <param name="kind">缺口种类。</param>
    public static string Code(SurfaceGapKind kind) => kind switch
    {
        SurfaceGapKind.ResolvedDeclared => "declared",
        SurfaceGapKind.ResolvedFamilySlot => "family-slot",
        SurfaceGapKind.ResolvedCatalog => "catalog",
        SurfaceGapKind.NotApplicableProperty => "not-applicable-property",
        SurfaceGapKind.CatalogNotReady => "catalog-not-ready",
        SurfaceGapKind.KeyNamespaceMismatch => "key-namespace-mismatch",
        SurfaceGapKind.NoBackgroundSlot => "no-background-slot",
        _ => "unknown",
    };

    /// <summary>是否为真缺口（需要可见化/入账）。</summary>
    /// <param name="kind">缺口种类。</param>
    public static bool IsGap(SurfaceGapKind kind)
        => kind is not (SurfaceGapKind.ResolvedDeclared or SurfaceGapKind.ResolvedFamilySlot
            or SurfaceGapKind.ResolvedCatalog or SurfaceGapKind.NotApplicableProperty);

    /// <summary>逐级证据（键序固定；三级各报各的真值，禁以常量冒充读数）。</summary>
    /// <param name="kind">缺口种类。</param>
    /// <param name="declaredCount">声明的材质引用条数（0 ⇒ 未声明）。</param>
    /// <param name="familySlot">族声明的槽名（可空）。</param>
    /// <param name="catalogKey">实际用于查目录的键。</param>
    /// <param name="catalogCount">目录条目数。</param>
    public static string Describe(
        SurfaceGapKind kind, int declaredCount, string? familySlot, string? catalogKey, int catalogCount)
        => "declared=" + (declaredCount > 0 ? "hit" : "empty")
           + ";family=" + (string.IsNullOrWhiteSpace(familySlot) ? "no-slot" : familySlot)
           + ";catalog=" + (string.IsNullOrWhiteSpace(catalogKey) ? "no-key" : catalogKey + "@" + catalogCount)
           + ";gap=" + Code(kind);
}

/// <summary>
/// 「每个控件只记一条」去重器（**唯一实现**）：弱表 + 一次性标记。
/// <para>同时提供「此前记过 miss、现在解析成功」的补记依据（<see cref="Forget"/>），
/// 否则日志里只留失败的快照，会把历史状态误读成当前状态。</para>
/// </summary>
/// <typeparam name="TKey">控件等引用类型键。</typeparam>
public sealed class PerControlOnce<TKey>
    where TKey : class
{
    private static readonly object Marker = new();
    private ConditionalWeakTable<TKey, object> _seen = new();

    /// <summary>标记并返回「首次」（true = 首次需要落日志）。</summary>
    /// <param name="key">键。</param>
    public bool TryMark(TKey key) => _seen.TryAdd(key, Marker);

    /// <summary>是否已标记（兼容别名，语义同 <see cref="IsMarked"/>）。</summary>
    /// <param name="key">键。</param>
    public bool TryGetValue(TKey key, out object? value) => _seen.TryGetValue(key, out value);

    /// <summary>标记（兼容别名，语义同 <see cref="TryMark"/> 的强制版）。</summary>
    /// <param name="key">键。</param>
    /// <param name="value">标记值（本类不消费，保留旧调用形态）。</param>
    public void Add(TKey key, object value) => _seen.Add(key, value);

    /// <summary>是否已标记。</summary>
    /// <param name="key">键。</param>
    public bool IsMarked(TKey key) => _seen.TryGetValue(key, out _);

    /// <summary>撤销标记（解析成功后调用；返回此前是否标记过）。</summary>
    /// <param name="key">键。</param>
    public bool Forget(TKey key) => _seen.Remove(key);

    /// <summary>整体重置（换档/重装配：新一轮计数从零开始）。</summary>
    public void Reset() => Interlocked.Exchange(ref _seen, new ConditionalWeakTable<TKey, object>());
}
