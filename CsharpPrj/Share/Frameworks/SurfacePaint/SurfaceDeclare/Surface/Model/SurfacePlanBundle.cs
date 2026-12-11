#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Card.Contract.Plan;
using Share.Conversation.Rendering.Surface.Contract;

namespace Share.Conversation.Rendering.Surface;

/// <summary>容器角色/层级（由声明 <c>parent</c> 链派生；不猜控件类型）。</summary>
/// <param name="View">表面视图键。</param>
/// <param name="ContainerKey">容器键。</param>
/// <param name="Role">声明角色。</param>
/// <param name="Tier">层级（root | nested）。</param>
/// <param name="Depth">父链深度（0 = 顶层）。</param>
public sealed record SurfaceRoleInfo(string View, string ContainerKey, string Role, string Tier, int Depth);

/// <summary>
/// <c>surface-plan</c> 的域产物（**唯一材质/结构来源**）：一个载体在全部表面视图上的解析结果。
/// <para>Composer 与两载体都只消费本产物，禁各自再调 <see cref="SurfaceResolver"/>。</para>
/// </summary>
/// <param name="Carrier">载体 id。</param>
/// <param name="ProfileId">外观档 id。</param>
/// <param name="Views">表面视图键 → 解析结果。</param>
/// <param name="Degradations">解析期降级原因（稳定去重）。</param>
public sealed record SurfacePlanBundle(
    string Carrier,
    string ProfileId,
    IReadOnlyDictionary<string, ResolvedSurface> Views,
    IReadOnlyList<SurfaceIssue> Degradations)
{
    /// <summary>
    /// 合并全部视图的容器（容器键去重、声明序优先），供只需要「全视图并集」的载体消费。
    /// <para>唯一派生点：容器逐字段取自 <see cref="Views"/> 的解析结果，不再重新解析；
    /// 问题取 <see cref="Degradations"/>（已定位、已稳定去重），不再按视图复制。</para>
    /// </summary>
    public ResolvedSurface Merged()
    {
        var containers = new Dictionary<string, ResolvedContainer>(StringComparer.Ordinal);
        var fingerprint = string.Empty;
        foreach (var surface in Views.Values)
        {
            if (fingerprint.Length == 0) fingerprint = surface.Fingerprint;
            foreach (var container in surface.Containers)
            {
                containers.TryAdd(container.Id, container);
            }
        }

        return new ResolvedSurface(
            "merged",
            ProfileId,
            Carrier,
            fingerprint,
            containers.Values.ToArray(),
            Degradations);
    }

    /// <summary>空产物（未装配；消费方必须显式降级）。</summary>
    public static readonly SurfacePlanBundle Empty = new(
        string.Empty,
        string.Empty,
        new Dictionary<string, ResolvedSurface>(StringComparer.Ordinal),
        Array.Empty<SurfaceIssue>());

    /// <summary>
    /// 计划级槽表（档内声明但没有任何容器承载的槽，如 <c>host_surface</c> / <c>nested_surface</c>）。
    /// <para>容器槽优先：本表只补「档里有、容器里没有」的槽，避免结构宿主因缺槽而整面无材质。</para>
    /// </summary>
    public IReadOnlyDictionary<string, ResolvedMaterial> PlanMaterials { get; init; } =
        new Dictionary<string, ResolvedMaterial>(StringComparer.Ordinal);

    /// <summary>外观令牌（档位已换值 + 用户覆盖；CSS 页场/指针增幅的同一来源）。</summary>
    public IReadOnlyDictionary<string, string> Tokens { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>声明原值令牌（未叠加用户覆盖；诊断/回退依据）。</summary>
    public IReadOnlyDictionary<string, string> DeclaredTokens { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>令牌来源（键 → declared | override；未列出的键均为 declared）。</summary>
    public IReadOnlyDictionary<string, string> TokenSources { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>表面设置（<c>surface_setting_*</c> 的扁平值；角色槽/引擎开关等）。</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>属性通道解析结果（WinForms 写入面；HTML 载体为空）。</summary>
    public IReadOnlyDictionary<string, ResolvedSurface> PropertyViews { get; init; } =
        new Dictionary<string, ResolvedSurface>(StringComparer.Ordinal);

    /// <summary>绘制通道面能力摘要（fill 能力词 + alpha 处理原因码；未解析 ⇒ 空串）。</summary>
    public SurfaceFaceSummary DrawFace { get; init; } = new(string.Empty, string.Empty);

    /// <summary>属性通道面能力摘要（<c>property_fill</c> 能力词 + alpha 处理原因码；无属性通道 ⇒ 空串）。</summary>
    public SurfaceFaceSummary PropertyFace { get; init; } = new(string.Empty, string.Empty);

    /// <summary>玻璃形态声明表（tier → 参数 + 染色；空 ⇒ 选层显式降级）。</summary>
    public UiBackend.SurfaceGlassLookTable GlassLook { get; init; } = UiBackend.SurfaceGlassLookTable.Empty;

    /// <summary>引擎光 look 子集（声明值；空 ⇒ 引擎按覆盖区派生）。</summary>
    public SurfaceLightLook EngineLight { get; init; } = SurfaceLightLook.Empty;

    /// <summary>角色 → 材质槽（**单源**：声明 <c>role_*_slot</c> → 生成表 → 本字典；解析期可整体覆盖）。</summary>
    public IReadOnlyDictionary<string, string> RoleSlots { get; init; } = SurfaceSlotsGenerated.RoleSlots;

    /// <summary>
    /// 窗口级页底决策（**唯一事实**：页色 + body 姿态 + 出口 + 合成能力 + 原因码）。
    /// <para>为什么不再单列 <c>PageColorArgb</c>/<c>HtmlBody</c>：三者同值双写会让「页色已改而 body 未改」
    /// 重新可能（SingleImplementation ②）；上限语义只说明本帧是否存在玻璃槽，不直接决定每个视图 body。</para>
    /// </summary>
    public UiPageDecision WindowPageDecision { get; init; } = new(null, UiHtmlBodyKind.Opaque);

    /// <summary>逐视图页底决策（键 = 计划视图；本视图无玻璃 ⇒ Opaque）。</summary>
    public IReadOnlyDictionary<string, UiPageDecision> PageDecisions { get; init; } =
        new Dictionary<string, UiPageDecision>(StringComparer.Ordinal);

    /// <summary>
    /// 按视图取页底决策（**唯一读取面**）：视图未登记 ⇒ 显式 <see cref="UiHtmlBodyKind.Opaque"/> + 原因码。
    /// <para>为什么不再回窗口级决策：窗口级结论是「上限」（本帧有没有玻璃槽），把它当默认值
    /// 等于把一个玻璃槽放大成整窗页面透明（分析 11.17 E3/H3）；未命中必须 fail-safe 到不透明。</para>
    /// </summary>
    /// <param name="view">视图键（可空）。</param>
    public UiPageDecision PageDecisionFor(string? view)
        => view is not null && PageDecisions.TryGetValue(view, out var decision)
            ? decision
            : new UiPageDecision(
                WindowPageDecision.PageColorArgb,
                UiHtmlBodyKind.Opaque,
                UiWriteOutlet.CssBackground,
                UiCarrierComposition.None,
                UiReason.Format(UiPresentationPolicy.ReasonOpaqueUndeclaredView, view ?? "-"));

    /// <summary>
    /// 该视图是否有**逐视图**页底决策（false ⇒ 调用方应把它记入未命中计数，暴露分辨率退化）。
    /// </summary>
    /// <param name="view">视图键（可空）。</param>
    public bool HasPageDecision(string? view)
        => view is not null && PageDecisions.ContainsKey(view);

    /// <summary>
    /// 整页页底决策（读面）：单页承载全部声明视图时，逐视图结论取合取——
    /// 任一视图不透明即整页不透明（禁把一个玻璃视图放大成整页透明）。
    /// <para>为什么需要聚合：宿主只有一份主题 CSS 推给所有 viewer，没有「每页一个视图」的事实
    /// （分析 11.17 E-02）；以控件名当视图键必然未命中，未命中再回落 Opaque 等于把逐视图分辨率丢掉。</para>
    /// <para>规则本体只有一份：<see cref="Conjoin"/>。本属性与计划装配期的页场指纹都调它，
    /// 不再各写一遍「首个 Opaque 视图原样返回」。</para>
    /// </summary>
    public UiPageDecision PageDecisionForPage() => Conjoin(Views.Keys, PageDecisions, PageDecisionFor(null));

    /// <summary>聚合否决码（归本类所有：合取规则就写在这里，码不另设第二处声明）。</summary>
    private const string ReasonAggregateOpaque = "page-aggregate-opaque";

    /// <summary>
    /// 逐视图页底结论的合取（**唯一实现**）：任一视图 Opaque ⇒ 整页 Opaque。
    /// <para>页底决策的**主语是「全部视图」**：原因码自述这是聚合结论，并把首个阻断视图与其自身原因
    /// 作为成分带出。旧写法把阻断视图的决策原样返回，上层日志于是用一张具体视图当页底主语——
    /// 2026-12-11 14:26 run 的页级行同时出现「主视图未解析」与「view=history …不支持透明」，即此形。</para>
    /// </summary>
    /// <param name="viewOrder">参与合取的视图键（按计划顺序）。</param>
    /// <param name="pageDecisions">逐视图页底决策。</param>
    /// <param name="windowDecision">无任何视图结论时的 fail-safe 来源（窗口级/undeclared-view）。</param>
    internal static UiPageDecision Conjoin(
        IEnumerable<string> viewOrder,
        IReadOnlyDictionary<string, UiPageDecision> pageDecisions,
        UiPageDecision windowDecision)
    {
        UiPageDecision? firstTransparent = null;
        UiPageDecision? firstBlocker = null;
        string? firstBlockerKey = null;
        var blockers = 0;
        var deciding = 0;
        foreach (var view in viewOrder)
        {
            if (!pageDecisions.TryGetValue(view, out var decision)) continue;
            deciding++;
            if (decision.HtmlBody == UiHtmlBodyKind.Opaque)
            {
                blockers++;
                if (firstBlocker is null)
                {
                    firstBlocker = decision;
                    firstBlockerKey = view;
                }

                continue;
            }

            firstTransparent ??= decision;
        }

        if (firstBlocker is not null)
        {
            return new UiPageDecision(
                firstBlocker.PageColorArgb,
                UiHtmlBodyKind.Opaque,
                firstBlocker.Outlet,
                firstBlocker.Composition,
                UiReason.Format(
                    ReasonAggregateOpaque,
                    $"blockers={blockers}/{deciding}/first={firstBlockerKey}/cause={firstBlocker.Reason}"));
        }

        return firstTransparent ?? windowDecision;
    }

    /// <summary>
    /// 逐面结论表（**唯一构建点 = <see cref="SurfaceFaceResolutionTable.Build"/>**；按槽读取）。
    /// <para>取代旧的「面 → 材质计划」字典：结论里同时带落笔材质、解释器计划与原因，消费方不再自己
    /// <c>FindMaterial</c> 后自判能不能画。</para>
    /// </summary>
    public SurfaceFaceResolutionTable FaceResolutions { get; init; } = SurfaceFaceResolutionTable.Empty;

    /// <summary>
    /// 能力契约（档级 <c>requires</c> ⊕ 结构槽 ⊕ 实际材质）：<see cref="SurfaceCapabilityContract.Violations"/>
    /// 非空即红。两载体与安装器只读本结果，禁各自再拼检查。
    /// </summary>
    public SurfaceCapabilityContract Contract { get; init; } = SurfaceCapabilityContract.Empty;

    /// <summary>
    /// 槽级透明性表（**装配期一次算完**：G1–G5 摊成行，G6 留给帧事实）。
    /// <para>为什么放在计划里：表的三类输入（契约裁决 / 载体准入 / 逐槽写出口）都在装配期闭合；
    /// 放到运行期逐帧重算会让「表说能透、像素不透」重新可能。</para>
    /// </summary>
    public UiTransparencyTable Transparency { get; init; } = UiTransparencyTable.Empty;

    /// <summary>本次构建的完整输入指纹（声明 + 选择 + 作用域 + 宿主结构事实）。</summary>
    public string EffectiveInputFingerprint { get; init; } = string.Empty;

    /// <summary>请求档（装配覆盖前的选择档；用于诊断请求/生效差异）。</summary>
    public string RequestedProfileId { get; init; } = string.Empty;

    /// <summary>计划输入代次；0 表示旧调用未提供，不冒充原子发布 revision。</summary>
    public long InputRevision { get; init; }

    /// <summary>按槽取透明性行（未建表/未登记 ⇒ null，调用方显式降级）。</summary>
    /// <param name="slot">材质槽。</param>
    public UiTransparencyRow? TransparencyRowFor(string slot) => Transparency.RowFor(slot);

    /// <summary>
    /// 按角色取材质槽（**唯一入口**：只读本产物的 <see cref="RoleSlots"/>；未登记 ⇒ 空串，缺表由门禁判红）。
    /// <para>为什么删掉「矩阵兜底」：默认值已由生成表填充，兜底只是同一条链的第二个入口（DUP-3）；
    /// 两处并存会让「同名角色落不同槽」重新可能。</para>
    /// </summary>
    /// <param name="role">角色（host/card/nested/leaf/region/stream…）。</param>
    public string RoleSlot(string? role)
    {
        if (string.IsNullOrWhiteSpace(role)) return string.Empty;
        return RoleSlots.TryGetValue(role!, out var slot) ? slot ?? string.Empty : string.Empty;
    }

    /// <summary>是否来自可用声明。</summary>
    public bool IsDeclared => Views.Count > 0;

    /// <summary>按槽取材质（**投影**：一律经逐面结论表；表未构建 ⇒ null，不退回第二套枚举）。</summary>
    /// <param name="slot">材质槽。</param>
    public ResolvedMaterial? FindMaterial(string slot) => FaceResolutions.Of(slot)?.Source;

    /// <summary>
    /// 槽枚举（**唯一顺序**）：视图容器槽按视图序优先，计划级槽表随后。
    /// <para>构建点（<see cref="SurfaceFaceResolutionTable.Build"/>）与读取点（<see cref="FindMaterial"/>）
    /// 共用本顺序，禁各自再写一遍「容器优先、计划兜底」。</para>
    /// </summary>
    /// <param name="views">视图 → 解析结果。</param>
    /// <param name="planMaterials">计划级槽表（可空）。</param>
    public static IEnumerable<SurfaceSlotSource> EnumerateSlots(
        IReadOnlyDictionary<string, ResolvedSurface> views,
        IReadOnlyDictionary<string, ResolvedMaterial>? planMaterials)
    {
        ArgumentNullException.ThrowIfNull(views);
        foreach (var pair in views)
        {
            foreach (var container in pair.Value.Containers)
            {
                foreach (var material in container.Materials)
                {
                    yield return new SurfaceSlotSource(pair.Key, material.Key, material.Value);
                }
            }
        }

        if (planMaterials is null) yield break;
        foreach (var pair in planMaterials)
        {
            yield return new SurfaceSlotSource(string.Empty, pair.Key, pair.Value);
        }
    }

    /// <summary>按槽取容器角色/层级（未命中 ⇒ null）。</summary>
    /// <param name="slot">材质槽。</param>
    public SurfaceRoleInfo? Describe(string slot)
    {
        if (string.IsNullOrEmpty(slot)) return null;
        foreach (var pair in Views)
        {
            var view = pair.Value;
            foreach (var container in view.Containers)
            {
                if (!container.Materials.ContainsKey(slot)) continue;
                return DescribeContainer(view, container);
            }
        }

        return null;
    }

    /// <summary>按卡片几何取角色（容器键优先，其次材质槽）。</summary>
    /// <param name="containerKey">容器键（可空）。</param>
    /// <param name="slot">材质槽。</param>
    public SurfaceRoleInfo? DescribeCard(string? containerKey, string slot)
    {
        if (!string.IsNullOrEmpty(containerKey))
        {
            foreach (var pair in Views)
            {
                var view = pair.Value;
                var container = view.Container(containerKey!);
                if (container is null) continue;
                return DescribeContainer(view, container);
            }
        }

        return Describe(slot);
    }

    /// <summary>容器角色/层级派生（**唯一实现**：父链深度与 tier）。</summary>
    private static SurfaceRoleInfo DescribeContainer(ResolvedSurface view, ResolvedContainer container)
    {
        var depth = 0;
        var tier = "root";
        var parent = container.Parent;
        var guard = 0;
        while (!string.IsNullOrEmpty(parent) && guard++ < 32)
        {
            tier = "nested";
            depth++;
            parent = view.Container(parent!)?.Parent;
        }

        return new SurfaceRoleInfo(view.View, container.Key, container.Role, tier, depth);
    }
}
