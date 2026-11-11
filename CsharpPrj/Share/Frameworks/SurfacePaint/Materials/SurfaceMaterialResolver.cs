#nullable enable

using System.Collections.Generic;
using Share.Conversation.Rendering.Surface;

namespace Share.SurfacePaint.Materials;

/// <summary>命中层级（<see cref="SurfaceMaterialBinding.Bound"/> 的 <c>Source</c> 取值域）。</summary>
public enum SurfaceMaterialSource
{
    /// <summary>声明面命中（<c>descriptor.SkinRefs</c>）。</summary>
    Declared = 0,

    /// <summary>族声明槽命中（与键空间无关，结构宿主的正路）。</summary>
    FamilySlot = 1,

    /// <summary>容器目录按键命中。</summary>
    Catalog = 2,

    /// <summary>全局回退命中（渲染后端会用它落笔，绑定必须与渲染同口径）。</summary>
    Global = 3,
}

/// <summary>未就绪原因（<see cref="SurfaceMaterialBinding.Pending"/> 的 <c>Reason</c> 取值域）。</summary>
public enum SurfaceMaterialPendingReason
{
    /// <summary>目录尚未装载（装饰早于装配）。</summary>
    CatalogNotReady = 0,
}

/// <summary>未解析原因（<see cref="SurfaceMaterialBinding.Unresolved"/> 的 <c>Reason</c> 取值域）。</summary>
public enum SurfaceMaterialMissReason
{
    /// <summary>目录已装载，但键空间与控件名不相交（命名域错位）。</summary>
    KeyNamespaceMismatch = 0,

    /// <summary>容器命中但无背景槽。</summary>
    NoBackgroundSlot = 1,
}

/// <summary>逐级证据（键序固定；各级各报各的真值，禁以常量冒充读数）。</summary>
/// <param name="DeclaredCount">声明的材质引用条数（0 ⇒ 未声明）。</param>
/// <param name="FamilySlot">族声明的槽名（可空）。</param>
/// <param name="CatalogKey">实际用于查目录的键。</param>
/// <param name="CatalogCount">目录条目数。</param>
/// <param name="Attempts">按求值顺序记录的尝试链（每级一条，结构化消费者/测试断言用）。</param>
public sealed record SurfaceMaterialTrace(
    int DeclaredCount,
    string? FamilySlot,
    string? CatalogKey,
    int CatalogCount,
    IReadOnlyList<string> Attempts)
{
    /// <summary>唯一文本化入口（稳定键序：declared / family / catalog）。</summary>
    public string Render()
        => "declared=" + DeclaredCount
           + ";family=" + (string.IsNullOrWhiteSpace(FamilySlot) ? "no-slot" : FamilySlot)
           + ";catalog=" + (string.IsNullOrWhiteSpace(CatalogKey) ? "no-key" : CatalogKey + "@" + CatalogCount);
}

/// <summary>
/// 解析输入（**已查好的结构事实**）：键空间桥接/别名规则仍由 <see cref="SurfaceMaterialCatalog.For"/> 单源负责，
/// 本类型只承载「各级是否命中 + 命中到什么」，因此 Resolver 无需再实现一遍键规则。
/// </summary>
public readonly record struct SurfaceMaterialQuery
{
    /// <summary>声明的材质引用条数。</summary>
    public int DeclaredCount { get; init; }

    /// <summary>声明面选中的材质（<c>SkinRefs</c> 槽选择结果）。</summary>
    public ResolvedMaterial? Declared { get; init; }

    /// <summary>族声明的材质槽名。</summary>
    public string? FamilySlot { get; init; }

    /// <summary>族槽解析出的材质。</summary>
    public ResolvedMaterial? FamilySlotMaterial { get; init; }

    /// <summary>用于查目录的键（控件名）。</summary>
    public string? CatalogKey { get; init; }

    /// <summary>目录里是否存在该容器键（区分「无背景槽」与「键域不一致」）。</summary>
    public bool CatalogContainerHit { get; init; }

    /// <summary>容器里选中的背景槽材质。</summary>
    public ResolvedMaterial? CatalogMaterial { get; init; }

    /// <summary>当前绘制目录条目数（0 ⇒ 未装载）。</summary>
    public int CatalogCount { get; init; }

    /// <summary>全局回退材质（渲染后端在材质为空时会用它落笔，绑定必须同口径）。</summary>
    public ResolvedMaterial? Global { get; init; }
}

/// <summary>
/// 材质解析器（**唯一解析入口**）：按「声明 → 族槽 → 目录 → 全局」固定段序求值，首命中即返回；
/// 全未命中且目录未装载 ⇒ <see cref="SurfaceMaterialBinding.Pending"/>，其余未命中 ⇒
/// <see cref="SurfaceMaterialBinding.Unresolved"/>。
/// <para>属性通道**不进入本解析器**：属性面不需要绘制材质，调用方须在调用前按通道分流；
/// 因此 <c>NotApplicableProperty</c> 在绑定路径上不可达（枚举值仍留给兼容判据使用）。</para>
/// <para>全局回退是显式一级：日志/断言能看到「全局回退命中」，不再与 <c>Unresolved</c> 混叫。</para>
/// </summary>
public static class SurfaceMaterialResolver
{
    /// <summary>解析一次材质（纯函数；不读写目录，输入即全部事实）。</summary>
    /// <param name="query">已查好的结构事实。</param>
    public static SurfaceMaterialBinding Resolve(SurfaceMaterialQuery query)
    {
        var attempts = new List<string>(4);

        attempts.Add("declared:" + (query.Declared is null ? "miss" : "hit"));
        if (query.Declared is { } declared)
        {
            return SurfaceMaterialBinding.Bound.Create(
                declared, SurfaceMaterialSource.Declared, Trace(query, attempts));
        }

        attempts.Add("family:" + (string.IsNullOrWhiteSpace(query.FamilySlot) ? "no-slot" : query.FamilySlot)
                     + ":" + (query.FamilySlotMaterial is null ? "miss" : "hit"));
        if (query.FamilySlotMaterial is { } familySlot)
        {
            return SurfaceMaterialBinding.Bound.Create(
                familySlot, SurfaceMaterialSource.FamilySlot, Trace(query, attempts));
        }

        attempts.Add("catalog:" + (string.IsNullOrWhiteSpace(query.CatalogKey) ? "no-key" : query.CatalogKey)
                     + "@" + query.CatalogCount + ":"
                     + (query.CatalogContainerHit ? (query.CatalogMaterial is null ? "no-slot" : "hit") : "miss"));
        if (query.CatalogMaterial is { } catalog)
        {
            return SurfaceMaterialBinding.Bound.Create(
                catalog, SurfaceMaterialSource.Catalog, Trace(query, attempts));
        }

        attempts.Add("global:" + (query.Global?.MaterialId ?? "none") + ":" + (query.Global is null ? "miss" : "hit"));
        if (query.Global is { } global)
        {
            // A 案：全局回退是绑定的显式一级——渲染后端会用同一材质落笔，绑定不得再叫 unresolved。
            return SurfaceMaterialBinding.Bound.Create(
                global, SurfaceMaterialSource.Global, Trace(query, attempts));
        }

        if (query.CatalogCount == 0)
        {
            return SurfaceMaterialBinding.Pending.Create(
                SurfaceMaterialPendingReason.CatalogNotReady, Trace(query, attempts));
        }

        return SurfaceMaterialBinding.Unresolved.Create(
            query.CatalogContainerHit ? SurfaceMaterialMissReason.NoBackgroundSlot
                                      : SurfaceMaterialMissReason.KeyNamespaceMismatch,
            Trace(query, attempts));
    }

    private static SurfaceMaterialTrace Trace(SurfaceMaterialQuery query, IReadOnlyList<string> attempts)
        => new(query.DeclaredCount, query.FamilySlot, query.CatalogKey, query.CatalogCount, attempts.ToArray());
}
