#nullable enable

using System;
using System.Collections.Generic;
using Card.Contract.Plan;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Contract;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Materials;

/// <summary>
/// 槽解析结局（**闭合三态**）：一次「槽 → 材质」解析只可能落在其中一支。
/// <para>为什么需要独立于 <see cref="SurfaceMaterialBinding"/>：后者描述的是**描述符级**绑定
/// （声明面 → 族槽 → 容器目录 → 全局回退），其 <c>Pending</c> 专指「目录尚未装载」；
/// 而本契约描述的是**槽级**事实（plan 是否承载该槽 / 档里是否声明该槽的材质），
/// 第三态「未声明」在绑定层没有对应项（空槽根本不会进入绑定解析）。两者状态轴不同，不能同型复用。</para>
/// <para>复用面：缺口一律落 <see cref="SurfaceGapKind"/>（唯一词表）与
/// <see cref="SkinDiagnostics.RecordGap"/>（唯一账本），本类型不另开枚举、不另开计数器。</para>
/// </summary>
public enum SurfaceSlotState
{
    /// <summary>已解析：拿到可落笔材质。</summary>
    Resolved = 0,

    /// <summary>缺失并带理由：调用方给了槽名，但 plan 与档都给不出该槽的材质。</summary>
    Missing = 1,

    /// <summary>未声明：调用方没有给出槽（空串）——没有任何人要求材质，调用方自行决定怎么画，且不算缺口。</summary>
    Undeclared = 2,
}

/// <summary>
/// 一次槽级解析结果（只读值）：状态 + 材质 + 来源 + 缺口。
/// <para><see cref="SurfaceSlotState.Resolved"/> 仍可能带缺口（<see cref="SurfaceGapKind.PlanSlotAbsent"/> /
/// <see cref="SurfaceGapKind.PagePlaneFace"/>）：材质可用但不合规——「能画」与「画对」必须分开记。</para>
/// </summary>
public readonly record struct SurfaceSlotBinding
{
    /// <summary>构造一次解析结果。</summary>
    /// <param name="slot">槽名（未声明 ⇒ 空串）。</param>
    /// <param name="state">结局。</param>
    /// <param name="material">材质（非 <see cref="SurfaceSlotState.Resolved"/> ⇒ null）。</param>
    /// <param name="source">来源（<see cref="SurfaceSlotState.Resolved"/> 时的命中层级）。</param>
    /// <param name="gap">缺口分类（null ⇒ 无发现；<see cref="SurfaceGapKind.CatalogNotReady"/> 属成因不属缺陷，入账由
    /// <see cref="SurfaceMaterialGap.IsGap"/> 闸门决定）。</param>
    /// <param name="detail">结构化细节（键序固定，供日志/断言直接比字面）。</param>
    public SurfaceSlotBinding(
        string slot,
        SurfaceSlotState state,
        ResolvedMaterial? material,
        SurfaceMaterialSource source,
        SurfaceGapKind? gap,
        string detail)
    {
        Slot = slot ?? string.Empty;
        State = state;
        Material = material;
        Source = source;
        Gap = gap;
        Detail = detail ?? string.Empty;
    }

    /// <summary>槽名（未声明 ⇒ 空串）。</summary>
    public string Slot { get; }

    /// <summary>结局。</summary>
    public SurfaceSlotState State { get; }

    /// <summary>可落笔材质（只有 <see cref="SurfaceSlotState.Resolved"/> 非空）。</summary>
    public ResolvedMaterial? Material { get; }

    /// <summary>命中层级（plan 容器 = <see cref="SurfaceMaterialSource.Catalog"/>；档内族槽兜底 = <see cref="SurfaceMaterialSource.FamilySlot"/>）。</summary>
    public SurfaceMaterialSource Source { get; }

    /// <summary>缺口分类（null ⇒ 无发现；分类见 <see cref="SurfaceGapKind"/>）。</summary>
    public SurfaceGapKind? Gap { get; init; }

    /// <summary>结构化细节（<c>slot=…;source=…</c> 或 <c>slot=…;why=…</c>）。</summary>
    public string Detail { get; }

    /// <summary>是否已解析出材质。</summary>
    public bool IsResolved => State == SurfaceSlotState.Resolved && Material is not null;

    /// <summary>缺口受控码（无缺口 ⇒ 空串；拼写单源 <see cref="SurfaceMaterialGap.Code"/>）。</summary>
    public string Code => Gap is { } kind ? SurfaceMaterialGap.Code(kind) : string.Empty;

    /// <summary>
    /// 统一判定投影（状态 + 受控原因码 + 细节）：诊断出口经 <c>Verdict.ToDiagnostic</c>，
    /// 调用方不再各自拼「码:主体:细节」串。
    /// </summary>
    public ContractFramework.Verdict.Verdict<SurfaceSlotState> ToVerdict()
        => new(State, Code, Detail);

    /// <summary>
    /// 把缺口并进**既有**降级账本（<see cref="SkinDiagnostics.Gaps"/>），按「目录代次 + 缺口码 + 槽 + 主体」去重。
    /// <para>去重理由：<see cref="SkinDiagnostics.RecordGap"/> 的口径是「按控件实例计一次」，而槽级缺口在每帧
    /// 每卡都会复现；不去重会把实例计数放大成帧计数，使既有断言失真。目录代次变化（重新装配）即清空去重集，
    /// 与 <see cref="SkinDiagnostics"/> 在装配时清零的行为对齐。</para>
    /// </summary>
    /// <param name="subject">主体（卡 key / 宿主 id；用于区分同一槽上的不同实例）。</param>
    public void Announce(string? subject = null)
    {
        if (Gap is not { } kind) return;
        if (!SurfaceMaterialGap.IsGap(kind)) return;

        var revision = SurfaceMaterialCatalog.Revision;
        var key = revision.ToString() + "|" + SurfaceMaterialGap.Code(kind) + "|" + Slot + "|" + (subject ?? string.Empty);
        lock (AnnounceGate)
        {
            if (AnnouncedRevision != revision)
            {
                Announced.Clear();
                AnnouncedRevision = revision;
            }

            if (!Announced.Add(key)) return;
        }

        SkinDiagnostics.RecordGap(kind);
    }

    private static readonly object AnnounceGate = new();
    private static readonly HashSet<string> Announced = new(StringComparer.Ordinal);
    private static long AnnouncedRevision = -1;
}

/// <summary>
/// 「槽 → 材质」解析契约（**唯一实现**）：plan 已承载该槽 ⇒ 取 plan；plan 没有但档里声明了该槽的族材质
/// ⇒ **槽级兜底**取档内材质（不是全局回退）；两者都没有 ⇒ 显式缺失。
/// <para>为什么必须有这一层：<see cref="SurfacePlanBundle"/> 只登记「容器承载的槽」，而结构宿主
/// （SplitContainer / SplitterPanel 的 <c>host_surface</c>）在声明侧有材质、在 plan 侧没有容器承载；
/// 旧实现由渲染后端用 <c>?? Global</c> 静默补成内容卡材质，导致「宿主被画成卡片」且不可见。</para>
/// <para>纪律：本类**不**读全局回退材质。缺失时返回 <see cref="SurfaceSlotState.Missing"/>，
/// 由调用方显式决定（不产面并记账 / 换别的面），后端不得替调用方选全局材质。</para>
/// </summary>
public static class SurfaceSlotMaterials
{
    /// <summary>解析一个槽（纯函数；不记账、不改目录）。</summary>
    /// <param name="plan">计划产物（可空；空 ⇒ 只能取档内族槽）。</param>
    /// <param name="slot">槽名（空/空白 ⇒ <see cref="SurfaceSlotState.Undeclared"/>）。</param>
    /// <param name="materials">窗口级材质源（null ⇒ 回落进程级目录，迁移期行为不变）。</param>
    public static SurfaceSlotBinding Resolve(
        SurfacePlanBundle? plan, string? slot, ISurfaceMaterialSource? materials = null)
    {
        var name = slot?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            // 未声明：没有任何人要求材质。不是缺口，调用方自行决定怎么画。
            return new SurfaceSlotBinding(
                string.Empty, SurfaceSlotState.Undeclared, null, SurfaceMaterialSource.Catalog,
                null, "slot=empty");
        }

        var resolution = plan?.FaceResolutions.Of(name);
        var inPlan = resolution?.Source;
        if (inPlan is not null)
        {
            // 「能画」与「画对」分开记：材质可达但该面的档位**不可达** ⇒ 进缺口账（不改绘制结论）。
            // 判据 = 解释器的稳定码 `tier-unavailable:<档>`；`tier-undeclared` / 材质未登记都不算缺口。
            var tierGap = HasTierUnavailable(resolution) ? SurfaceGapKind.TierUnavailable : (SurfaceGapKind?)null;
            return new SurfaceSlotBinding(
                name, SurfaceSlotState.Resolved, inPlan, SurfaceMaterialSource.Catalog,
                IsPagePlane(inPlan) ? SurfaceGapKind.PagePlaneFace : tierGap,
                "slot=" + name + ";source=catalog" + (tierGap is null ? string.Empty : ";plan=" + resolution!.Reason));
        }

        // 窗口级发布优先：给了源就**只**读它（不得在缺口时偷偷回落到进程级目录）。
        ResolvedMaterial? declared;
        bool hasPublished;
        if (materials is not null)
        {
            var publication = materials.Materials;
            declared = publication.FamilyDraw is { } family && family.TryGetValue(name, out var viaWindow)
                ? viaWindow
                : null;
            hasPublished = publication.HasPublishedSurfaces;
        }
        else
        {
            declared = SurfaceMaterialCatalog.FamilyDraw(name);
            hasPublished = SurfaceMaterialCatalog.HasPublishedSurfaces;
        }

        // 槽级兜底：plan 没有容器承载该槽，但档里对该槽声明了族材质 ⇒ 用声明的材质，而不是全局回退。
        if (declared is not null)
        {
            return new SurfaceSlotBinding(
                name, SurfaceSlotState.Resolved, declared, SurfaceMaterialSource.FamilySlot,
                IsPagePlane(declared) ? SurfaceGapKind.PagePlaneFace : SurfaceGapKind.PlanSlotAbsent,
                "slot=" + name + ";source=family-slot");
        }

        if (!hasPublished)
        {
            // CatalogNotReady 不是缺口（SurfaceMaterialGap.IsGap 为 false），构造时会被归一成 null。
            return new SurfaceSlotBinding(
                name, SurfaceSlotState.Missing, null, SurfaceMaterialSource.FamilySlot,
                SurfaceGapKind.CatalogNotReady, "slot=" + name + ";why=catalog-not-ready");
        }

        return new SurfaceSlotBinding(
            name, SurfaceSlotState.Missing, null, SurfaceMaterialSource.FamilySlot,
            SurfaceGapKind.SlotMaterialAbsent, "slot=" + name + ";why=no-material");
    }

    /// <summary>
    /// 边缘审计：结构宿主需要的 1px 边是否还有可画来源（材质自身 stroke 层，其次同档全局玻璃材质的 stroke 层）。
    /// <para>判据与绘制侧单源：直接用 <see cref="SurfaceFrameEdgePainter.EdgeStrokeFor"/> 的取值结果，
    /// 不在本类另写一套「哪一层算描边」。</para>
    /// </summary>
    /// <param name="material">宿主当前材质（可空）。</param>
    public static SurfaceGapKind? AuditEdge(ResolvedMaterial? material)
        => SurfaceFrameEdgePainter.EdgeStrokeFor(material) is null
            ? SurfaceGapKind.EdgeSourceMissing
            : null;

    /// <summary>该面是否因档位不可达而不可兑现（判据 = 解释器稳定码前缀；材质未登记/未声明档都不算）。</summary>
    /// <param name="resolution">逐面结论（可空）。</param>
    private static bool HasTierUnavailable(SurfaceFaceResolution? resolution)
    {
        if (resolution is not { } res) return false;
        foreach (var code in res.Plan.Degradations)
        {
            // 前缀与生产者同源（SurfaceReasonCode），禁在此手拼受控码文本。
            if (code.StartsWith(SurfaceReasonCode.Of(SurfaceReason.TierUnavailable) + ":", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>
    /// 该材质的面是否等于页底色（= 控件在页面上没有任何可辨的面）。
    /// <para>页底色本体单源 = Card 计划 <c>engine.ui.tokens.page_fill</c>；<see cref="SurfaceMaterialCatalog.PageBackground"/>
    /// 只是它的发布投影（唯一写入口 <see cref="SurfaceMaterialCatalog.Publish"/>）。本类只读投影，
    /// 禁另写一遍「首个不透明填充」，也禁在此再推导页色。</para>
    /// </summary>
    /// <param name="material">已解析材质（可空）。</param>
    public static bool IsPagePlane(ResolvedMaterial? material)
    {
        if (material is null) return false;
        if (SurfaceMaterialCatalog.PageBackground is not { } page) return false;

        var pageArgb = page.ToArgb();
        return UiMaterialFillPolicy.TrySelectFill(SurfaceMaterialFace.FillLayersOf(material), out var selected)
               && SurfaceColorComposition.Over((int)selected, pageArgb) == pageArgb;
    }
}
