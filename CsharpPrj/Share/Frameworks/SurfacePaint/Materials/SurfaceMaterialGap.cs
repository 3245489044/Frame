#nullable enable

using System;
using ContractFramework.Codes;

namespace Share.SurfacePaint.Materials;

/// <summary>
/// 材质缺口分类（**唯一受控词表**）：一次解析的结局，日志、断言与计数共读同一枚举。
/// <para>为什么必须单源：旧实现把「目录还没装载」「键域根本对不上」「属性通道本就不需要」三种
/// 互斥成因压成同一个 <c>container-absent</c>，于是同一事实在日志里是 WARNING、在判据里是 <c>Pending(⊥)</c>，
/// 任何"多少条未解析"的统计都无法复算。</para>
/// <para>所属层级 = 框架（<c>Share.SurfacePaint.Materials</c>）：Compat 只保留转发别名，禁第二份判定。</para>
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

    /// <summary>档里已声明该槽的族材质，但 plan 没有任何容器承载该槽（槽级兜底已接管绘制）。</summary>
    PlanSlotAbsent = 7,

    /// <summary>槽名已给出，但 plan、族槽目录、容器目录都没有该槽的材质。</summary>
    SlotMaterialAbsent = 8,

    /// <summary>槽材质已解析，但没有可画的描边层（结构宿主的 <c>stroke-source-missing</c>）。</summary>
    EdgeSourceMissing = 9,

    /// <summary>解析到的面就是页底色（回退到页色 ⇒ 该控件没有任何可辨的面）。</summary>
    PagePlaneFace = 10,

    /// <summary>材质解析到了，但逐面结论说该面不可兑现（档位未解析/算子缺失且无回退）。</summary>
    TierUnavailable = 11,
}

/// <summary>材质缺口分类器（纯函数；判据载体 = 计数与键命中结果等结构事实）。</summary>
public static class SurfaceMaterialGap
{
    /// <summary>
    /// 缺口受控码集（**唯一码表**）：<see cref="Code"/> 的输出必须在本表登记。
    /// <para>未登记（新增枚举却忘记登记）⇒ <see cref="Code"/> 抛，不再静默写 <c>unknown</c>。</para>
    /// </summary>
    public static readonly CodeSet Codes = new(
        "surface-gap",
        "declared",
        "family-slot",
        "catalog",
        "not-applicable-property",
        "catalog-not-ready",
        "key-namespace-mismatch",
        "no-background-slot",
        "plan-slot-absent",
        "slot-material-absent",
        "edge-source-missing",
        "page-plane-face",
        "tier-unavailable");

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

    /// <summary>受控码（日志 <c>gap=</c> 字段与断言读同一拼写；未登记 ⇒ 抛）。</summary>
    /// <param name="kind">缺口种类。</param>
    public static string Code(SurfaceGapKind kind) => Codes.Require(kind switch
    {
        SurfaceGapKind.ResolvedDeclared => "declared",
        SurfaceGapKind.ResolvedFamilySlot => "family-slot",
        SurfaceGapKind.ResolvedCatalog => "catalog",
        SurfaceGapKind.NotApplicableProperty => "not-applicable-property",
        SurfaceGapKind.CatalogNotReady => "catalog-not-ready",
        SurfaceGapKind.KeyNamespaceMismatch => "key-namespace-mismatch",
        SurfaceGapKind.NoBackgroundSlot => "no-background-slot",
        SurfaceGapKind.PlanSlotAbsent => "plan-slot-absent",
        SurfaceGapKind.SlotMaterialAbsent => "slot-material-absent",
        SurfaceGapKind.EdgeSourceMissing => "edge-source-missing",
        SurfaceGapKind.PagePlaneFace => "page-plane-face",
        SurfaceGapKind.TierUnavailable => "tier-unavailable",
        _ => string.Empty,
    });

    /// <summary>
    /// 是否为真缺口（**唯一闸门**：记账/告警必须先过本谓词）。
    /// <para><see cref="SurfaceGapKind.CatalogNotReady"/> 不是缺口（目录未装载不是缺陷，装载后应重解析）——
    /// 与 <see cref="Compat.SkinDiagnostics.RecordGap"/> 的既有约定一致。</para>
    /// <para>调用方即使忘记判断，<see cref="Compat.SkinDiagnostics.RecordGap"/> 也会在内部再拦一次。</para>
    /// </summary>
    /// <param name="kind">缺口种类。</param>
    public static bool IsGap(SurfaceGapKind kind)
        => kind is not (SurfaceGapKind.ResolvedDeclared or SurfaceGapKind.ResolvedFamilySlot
            or SurfaceGapKind.ResolvedCatalog or SurfaceGapKind.NotApplicableProperty
            or SurfaceGapKind.CatalogNotReady);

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
