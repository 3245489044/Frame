#nullable enable

using System;
using System.Collections.Generic;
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

    /// <summary>角色 → 材质槽（声明 <c>role_*_slot</c>；未声明 ⇒ 内置约定）。</summary>
    public IReadOnlyDictionary<string, string> RoleSlots { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// 面 → 材质计划（解释器产物，按槽去重保序）。
    /// <para>**绑定面**：槽 → <see cref="ResolvedMaterial.MaterialId"/> 已由本包解析，解释器只做
    /// 「材质 × 载体通道 × 档位事实 → 计划」，因此消费方无需再自己找材质 id。</para>
    /// </summary>
    public IReadOnlyDictionary<string, SurfaceMaterialPlan> MaterialPlans { get; init; } =
        new Dictionary<string, SurfaceMaterialPlan>(StringComparer.Ordinal);

    /// <summary>
    /// 能力契约（档级 <c>requires</c> ⊕ 结构槽 ⊕ 实际材质）：<see cref="SurfaceCapabilityContract.Violations"/>
    /// 非空即红。两载体与安装器只读本结果，禁各自再拼检查。
    /// </summary>
    public SurfaceCapabilityContract Contract { get; init; } = SurfaceCapabilityContract.Empty;

    /// <summary>
    /// 按角色取材质槽（未声明 ⇒ 内置约定；未知角色 ⇒ 原样返回）。
    /// <para>内置约定必须覆盖**声明里真实出现的全部角色**：旧表漏了 <c>region</c>，于是区域容器的
    /// 角色槽解析为空、<see cref="DescribeCard"/> 回落到控件族槽（<c>panel_surface</c>）——
    /// 每个区域各得一张完整卡（渐变 + 1px 边 + 阴影 + 6px 谱环 + 再一次 backdrop 模糊），
    /// 这就是嵌套套娃的直接来源；而专为消层叠声明的 <c>region_surface → panel_region_ref</c> 永不被派生。
    /// 这里补上 <c>region</c>，使「区域只保留单层区域底色」在角色路径上真正生效。</para>
    /// </summary>
    /// <param name="role">角色（host/card/nested/leaf/region/stream…）。</param>
    public string RoleSlot(string? role)
    {
        if (string.IsNullOrWhiteSpace(role)) return string.Empty;
        if (RoleSlots.TryGetValue(role!, out var slot) && slot.Length > 0) return slot;
        return role!.ToLowerInvariant() switch
        {
            "host" => "host_surface",
            "card" => "panel_surface",
            "nested" => "nested_surface",
            "leaf" => "leaf_surface",
            "region" => "region_surface",
            "stream" => "nested_surface",
            _ => string.Empty,
        };
    }

    /// <summary>是否来自可用声明。</summary>
    public bool IsDeclared => Views.Count > 0;

    /// <summary>按槽取材质（跨视图首个命中 → 计划级槽表；未命中 ⇒ null）。</summary>
    /// <param name="slot">材质槽。</param>
    public ResolvedMaterial? FindMaterial(string slot)
    {
        if (string.IsNullOrEmpty(slot)) return null;
        foreach (var view in Views.Values)
        {
            foreach (var container in view.Containers)
            {
                if (container.Materials.TryGetValue(slot, out var material)) return material;
            }
        }

        return PlanMaterials.TryGetValue(slot, out var planned) ? planned : null;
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
